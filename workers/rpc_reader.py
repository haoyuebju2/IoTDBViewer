"""Read-only IoTDB RPC worker. Requests and credentials arrive over a private stdin pipe."""
from itertools import islice
import json
import re
import sys
from datetime import datetime

from iotdb.Session import Session
import pandas as pd

TREE_NODE = r"(?:[\w\u0080-\U0010ffff]+|`(?:[^`]|\x60\x60)+`)"
READ_GRANTS = {"READ_DATA", "READ_SCHEMA", "READ_TIMESERIES", "SELECT"}


def tree_path(value):
    if not re.fullmatch(r"root(?:\." + TREE_NODE + ")+", value):
        raise ValueError("设备路径格式无效")
    return value


def identifier(value, quote):
    if not value or "\0" in value:
        raise ValueError("对象名称无效")
    return quote + value.replace(quote, quote * 2) + quote


CONDITION = re.compile(
    r"\s*(?P<field>[^\W\d]\w*)\s*(?P<op><=|>=|<>|!=|=|<|>)\s*"
    r"(?P<value>'[^'\\\x00-\x1f]*'|[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?|true|false)",
    re.IGNORECASE,
)


def where_clause(expression, table):
    expression = expression.strip()
    if not expression:
        return ""
    if len(expression) > 2048:
        raise ValueError("筛选条件最长为 2048 个字符")
    clauses = []
    pos = 0
    while pos < len(expression):
        match = CONDITION.match(expression, pos)
        if not match:
            raise ValueError("筛选格式示例：volume > 0 AND symbol = 'CU'。文本值请用单引号。")
        field, op, value = match.groups()
        if field.lower() == "time":
            field = "time"
            if value.startswith("'"):
                timestamp = value[1:-1]
                if not re.fullmatch(r"\d{4}-\d\d-\d\d(?:[ T]\d\d:\d\d:\d\d(?:\.\d{1,9})?(?:Z|[+-]\d\d:\d\d)?)?", timestamp):
                    raise ValueError("时间格式示例：time >= '2026-12-01 09:00:00'")
                datetime.fromisoformat(timestamp)
                value = ("TIMESTAMP " + value if table else timestamp.replace(" ", "T"))
        else:
            field = identifier(field, '"' if table else "`")
        clauses.append(f"{field} {op} {value}")
        pos = match.end()
        if pos < len(expression):
            separator = re.match(r"\s+AND\s+", expression[pos:], re.IGNORECASE)
            if not separator:
                raise ValueError("请用 AND 连接多个比较条件。")
            pos += separator.end()
    return " WHERE " + " AND ".join(clauses)


def result_rows(result, columns):
    while (record := result.next()) is not None:
        fields = [None if pd.isna(f.value) else
                  (f.value.hex() if isinstance(f.value, bytes) and f.get_data_type() == 10
                   else f.get_string_value()) for f in record.get_fields()]
        if len(columns) == len(fields) + 1:
            fields.insert(0, str(record.get_timestamp()))
        if len(columns) != len(fields):
            raise ValueError("返回列数不一致")
        yield fields


def read(session, sql, timeout=15000):
    result = session.execute_query_statement(sql, timeout)
    try:
        columns = list(result.get_column_names())
        return columns, list(result_rows(result, columns)), [t.name for t in result.get_column_types()]
    finally:
        result.close_operation_handle()


def verify(session, username, quote):
    cols, rows, _ = read(session, "LIST PRIVILEGES OF USER " + identifier(username, quote))
    normalized = [str(c).lower().replace(" ", "").replace("_", "") for c in cols]
    priv = next((i for i, c in enumerate(normalized) if c in {"privilege", "privileges"}), None)
    grant = next((i for i, c in enumerate(normalized) if c in {"grantoption", "withgrantoption"}), None)
    if priv is None or not rows:
        raise ValueError("无法确认账号具备只读权限，请检查服务端授权。")
    for row in rows:
        rights = {v.strip().upper() for v in (row[priv] or "").split(",")}
        if not rights <= READ_GRANTS or (grant is not None and str(row[grant]).lower() not in {"false", "0"}):
            raise ValueError("该账号具有只读范围以外的权限，请换用已授权的只读账号。")


class Connection:
    def __init__(self):
        self.session = None
        self.key = None
        self.result = None
        self.rows = None
        self.pending = None

    def end_preview(self):
        result, self.result = self.result, None
        self.rows = self.pending = None
        if result is not None:
            result.close_operation_handle()

    def page(self):
        if self.rows is None:
            raise ValueError("查询已结束，请重新打开数据预览。")
        batch = [] if self.pending is None else [self.pending]
        batch.extend(islice(self.rows, 100 - len(batch)))
        self.pending = next(self.rows, None)
        more = self.pending is not None
        if not more:
            self.end_preview()
        return {"rows": batch, "more": more}

    def close(self):
        session, self.session = self.session, None
        self.key = None
        try:
            self.end_preview()
        finally:
            if session is not None:
                session.close()

    def get(self, req, user, table):
        key = (req["host"], int(req["port"]), user, req["password"], table)
        if self.session is None or key != self.key:
            self.close()
            session = Session(*key[:4], fetch_size=101, enable_redirection=False, connection_timeout_in_ms=15000)
            session.sql_dialect = "table" if table else "tree"
            session.open(False)
            self.session, self.key = session, key
        return self.session


# Match a complete read-only statement before opening a session. Only built-in
# aggregate functions are accepted, since a server may have custom UDFs.
def query_sql(text, table):
    sql = text.strip().removesuffix(";").strip()
    if not sql or len(sql) > 32768:
        raise ValueError("请输入一条只读 SQL（最多 32768 字符）。")
    word = r"(?:[^\W\d]\w*|[0-9]+\w+)"
    quoted = r'"(?:[^"\\\x00-\x1f]|"")+"' if table else r"`(?:[^`\\\x00-\x1f]|``)+`"
    name = rf"(?:{quoted}|{word})"
    path = rf"{name}(?:\.(?:{name}|\*\*?))*"
    field = rf"(?:{path}|\*)"
    func = r"(?:COUNT|SUM|AVG|MIN|MAX|MIN_VALUE|MAX_VALUE|FIRST_VALUE|LAST_VALUE)"
    column = rf"(?:{func}\s*\(\s*{field}\s*\)|{field})(?:\s+AS\s+{name})?"
    value = r"(?:[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:e[+-]?\d+)?|(?:TIMESTAMP\s+)?'[^'\\\x00-\x1f]*'|TRUE|FALSE)"
    condition = rf"{path}\s*(?:>=|<=|<>|!=|=|>|<)\s*{value}"
    select = (rf"SELECT\s+{column}(?:\s*,\s*{column})*\s+FROM\s+{path}"
              rf"(?:\s+WHERE\s+{condition}(?:\s+(?:AND|OR)\s+{condition})*)?"
              rf"(?:\s+ORDER\s+BY\s+{path}(?:\s+(?:ASC|DESC))?)?"
              rf"(?:\s+LIMIT\s+\d+)?(?:\s+OFFSET\s+\d+)?")
    catalog = (rf"(?:SHOW\s+DATABASES|SHOW\s+TABLES(?:\s+FROM\s+{name})?|DESC(?:RIBE)?\s+{path})" if table
               else rf"(?:SHOW\s+DATABASES|SHOW\s+(?:DEVICES|TIMESERIES)(?:\s+{path})?(?:\s+LIMIT\s+\d+)?)")
    if not re.fullmatch(rf"(?:{select}|{catalog})", sql, re.IGNORECASE):
        raise ValueError("支持单条 SELECT、常用内置聚合及目录查询；请检查 SQL 是否符合当前模型和支持的语法。")
    return sql


def tsfile_space(session, db):
    columns, rows, _ = read(session, "SHOW REGIONS")
    names = [c.lower() for c in columns]
    if "tsfilesize" not in names:
        return "当前版本未提供 TsFileSize"
    total = 0.0
    units = ["B", "KB", "MB", "GB", "TB", "PB"]
    for row in rows:
        region = dict(zip(names, row))
        if region["database"] != db or region["type"] != "DataRegion":
            continue
        value = re.fullmatch(r"([0-9]+(?:\.[0-9]+)?)\s*([KMGTPE]?B)", str(region["tsfilesize"]).strip(), re.I)
        if not value or value[2].upper() not in units:
            return "部分分区尚未提供大小"
        total += float(value[1]) * 1024 ** units.index(value[2].upper())
    for unit in units:
        if total < 1024 or unit == units[-1]:
            return f"{total:,.2f} {unit}"
        total /= 1024


def property_details(session, op, db, table):
    if op == "property_nodes":
        cols, rows, _ = read(session, "SHOW CLUSTER")
    elif op == "property_regions":
        cols, rows, _ = read(session, "SHOW REGIONS")
        index = [c.lower() for c in cols].index("database")
        rows = [r for r in rows if r[index] == db]
    elif table:
        literal = "'" + db.replace("'", "''") + "'"
        fields = ('"database", "ttl(ms)"' if op == "property_ttl" else
                  '"database", schema_replication_factor, data_replication_factor')
        cols, rows, _ = read(session, 'SELECT ' + fields + ' FROM information_schema.databases WHERE "database" = ' + literal)
    elif op == "property_replicas":
        cols, rows, _ = read(session, "SHOW DATABASES " + tree_path(db))
    else:
        database = tree_path(db)
        cols, rows, _ = read(session, "SHOW ALL TTL")
        def relevant(path):
            if path.endswith(".**"):
                prefix = path[:-3]
                if database == prefix or database.startswith(prefix + "."):
                    return True
            return path == database or path.startswith(database + ".")
        rows = [r for r in rows if relevant(r[0])]
    return {"columns": cols, "rows": rows}


def properties(session, db, table, count_rows):
    items = []
    def metric(label, get):
        try:
            value = get()
        except Exception as error:
            value = "无法读取 · " + str(error)
        items.append(f"{label}　{value:,}" if isinstance(value, int) else f"{label}　{value}")

    def table_counts(template):
        source = identifier(db, '"')
        _, tables, _ = read(session, "SHOW TABLES FROM " + source)
        return sum(int(read(session, template + source + "." + identifier(row[0], '"'))[1][0][-1])
                   for row in tables)

    if count_rows:
        if table:
            metric("记录数", lambda: table_counts("SELECT COUNT(*) FROM "))
        else:
            def device_rows():
                _, devices, _ = read(session, "SHOW DEVICES " + tree_path(db) + ".**")
                total = 0
                for device in devices:
                    sql = "SELECT COUNT_TIME(*) FROM " + tree_path(device[0])
                    _, counts, _ = read(session, sql, 120000)
                    total += int(counts[0][-1]) if counts else 0
                return total
            metric("记录数（各设备时间戳数之和）", device_rows)
        return {"items": items}

    metric("IoTDB 服务端版本", lambda: read(session, "SHOW VERSION")[1][0][0])
    if db:
        if table:
            metric("表数", lambda: len(read(session, "SHOW TABLES FROM " + identifier(db, '"'))[1]))
            metric("设备数（各表合计）", lambda: table_counts("COUNT DEVICES FROM "))
        else:
            scope = tree_path(db) + ".**"
            metric("设备数", lambda: int(read(session, "COUNT DEVICES " + scope)[1][0][-1]))
            metric("时间序列数", lambda: int(read(session, "COUNT TIMESERIES " + scope)[1][0][-1]))
        metric("TsFile 占用（含副本）", lambda: tsfile_space(session, db))
    return {"items": items}


def run(req, connection=None):
    user = req["user"].strip()
    if not user:
        raise ValueError("请填写用户名。")
    table = req["model"] == "表模型"
    custom = query_sql(req.get("filter", ""), table) if req["op"] == "sql" else None
    own_connection = connection is None
    if own_connection:
        connection = Connection()
    session = connection.get(req, user, table)
    try:
        if req["op"] == "more":
            return connection.page()
        connection.end_preview()
        if user != "root":
            verify(session, user, '"' if table else "`")
        op, db, obj = req["op"], req.get("database", ""), req.get("object", "")
        if op in {"property_nodes", "property_regions", "property_replicas", "property_ttl"}:
            return property_details(session, op, db, table)
        if op in {"properties", "property_rows"}:
            return properties(session, db, table, op == "property_rows")
        if op == "databases":
            sql = "SHOW DATABASES"
        elif op == "path_children" and not table:
            sql = "SHOW CHILD PATHS " + ("root" if db == "root" else tree_path(db))
        elif op == "objects":
            sql = ("SHOW TABLES FROM " + identifier(db, '"') if table else
                   "SHOW DEVICES " + tree_path(db) + ".**")
        elif op == "database_schema":
            if table:
                literal = "'" + db.replace("'", "''") + "'"
                sql = 'SELECT * FROM information_schema.columns WHERE "database" = ' + literal
            else:
                sql = "SHOW TIMESERIES " + tree_path(db) + ".**"
        elif op == "object_schema":
            if table:
                sql = "DESCRIBE " + identifier(db, '"') + "." + identifier(obj, '"')
            else:
                sql = "SHOW TIMESERIES " + tree_path(obj) + ".*"
        elif op in {"preview", "sql"}:
            if op == "sql":
                sql = custom
            else:
                source = (identifier(db, '"') + "." + identifier(obj, '"') if table else tree_path(obj))
                sql = "SELECT * FROM " + source + where_clause(req.get("filter", ""), table) + " ORDER BY TIME ASC"
            connection.result = result = session.execute_query_statement(sql, 15000)
            columns = list(result.get_column_names())
            types = [t.name for t in result.get_column_types()]
            connection.rows = result_rows(result, columns)
            return {**connection.page(), "columns": columns, "column_types": types,
                    "timestamp_precision": getattr(session, "_Session__time_precision", "ms")}
        else:
            raise ValueError("未知操作")
        cols, rows, types = read(session, sql)
    except Exception:
        connection.close()
        raise
    finally:
        if own_connection:
            connection.close()
    if op in {"databases", "objects", "path_children"}:
        return {"items": [str(row[0]) for row in rows]}
    return {"columns": cols, "rows": rows, "column_types": types,
            "timestamp_precision": getattr(session, "_Session__time_precision", "ms")}



def respond(payload, connection=None):
    try:
        reply = run(json.loads(payload.decode("utf-8-sig")), connection)
    except Exception as exc:
        reply = {"error": str(exc) or type(exc).__name__}
    if connection is not None:
        reply["connected"] = connection.session is not None
    return json.dumps(reply, ensure_ascii=False).encode("utf-8")


if __name__ == "__main__":
    if "--serve" in sys.argv:
        connection = Connection()
        try:
            for line in sys.stdin.buffer:
                sys.stdout.buffer.write(respond(line, connection) + b"\n")
                sys.stdout.buffer.flush()
        finally:
            connection.close()
    else:
        sys.stdout.buffer.write(respond(sys.stdin.buffer.read()))
