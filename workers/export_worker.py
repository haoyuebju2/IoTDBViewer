"""File writers used by explicit desktop export jobs."""
import csv
from contextlib import closing, contextmanager, ExitStack
from datetime import date
from itertools import islice
import json
import os
from pathlib import Path
import sys
import tempfile

# In isolated mode the executable does not add the script directory to sys.path.
sys.path.insert(0, str(Path(__file__).resolve().parent))
from rpc_reader import Connection, query_sql, read, result_rows, tree_path, verify


def emit(**data):
    sys.stdout.buffer.write(json.dumps(data, ensure_ascii=False).encode("utf8") + b"\n")
    sys.stdout.buffer.flush()


@contextmanager
def records(req):
    mode = req["mode"]
    if mode == "screen":
        rows = req["rows"]
        yield req["headers"], req["types"], iter(rows), len(rows)
        return
    with closing(Connection()) as connection:
        table = req["model"] == "表模型"
        session = connection.get(req, req["user"], table)

        if req["user"] != "root":
            verify(session, req["user"], '"' if table else "`")
        total = None
        if mode == "sql":
            sql = query_sql(req["sql"], table)
        elif mode == "contract" and not table:
            path = tree_path(req["device"])
            first = date.fromisoformat(req.get("start") or req["day"]).isoformat()
            last = date.fromisoformat(req.get("end") or req["day"]).isoformat()
            if last < first:
                raise ValueError("结束交易日早于开始交易日")
            headers, schema, _ = read(session, "SHOW TIMESERIES " + path + ".TradingDay")
            if not schema:
                raise ValueError("该设备缺少 TradingDay 字段")
            dtype = schema[0][next(i for i,h in enumerate(headers) if h.lower()=="datatype")]
            def between(lo, hi):
                return f"(TradingDay >= {lo} AND TradingDay <= {hi})"
            compact_first, compact_last = first.replace("-", ""), last.replace("-", "")
            if dtype in {"INT32","INT64"}:
                predicate = between(compact_first, compact_last)
            else:
                predicate = between(repr(first), repr(last))
                if dtype != "DATE":
                    predicate += " OR " + between(repr(compact_first), repr(compact_last))
            tail = " FROM " + path + " WHERE " + predicate
            _, counts, _ = read(session, "SELECT COUNT(TradingDay)" + tail)
            total = int(counts[0][-1]) if counts else 0
            sql = "SELECT *" + tail + " ORDER BY time ASC"
        else:
            raise ValueError("不支持的导出来源")
        result = session.execute_query_statement(sql, 0)
        try:
            cols = list(result.get_column_names())
            types = [t.name for t in result.get_column_types()]
            labels = [h.removeprefix(path + ".") for h in cols] if mode == "contract" else cols
            yield labels, types, result_rows(result, cols), total
        finally:
            result.close_operation_handle()


def convert(row, types, screen):
    out = []
    for value, kind in zip(row, types):
        if value is None or value == "":
            out.append(None)
        elif kind in ("INT32","INT64","FLOAT","DOUBLE"):
            num = value.replace(",", "") if screen else value
            out.append(int(num) if kind.startswith("INT") else float(num))
        elif kind == "BOOLEAN":
            out.append(value.lower()=="true")
        else:
            out.append(value)
    return out


class Writer:
    def __init__(self, stack, path, ext, headers, types):
        self.ext, self.headers, self.types = ext, headers, types
        if ext in ("csv","txt"):
            stream = stack.enter_context(path.open("w", encoding="utf-8-sig", newline=""))
            self.writer = csv.writer(stream,delimiter="," if ext=="csv" else "\t")
            self.writer.writerow(headers)
        elif ext=="xlsx":
            import xlsxwriter
            self.book = stack.enter_context(xlsxwriter.Workbook(str(path),{"constant_memory":True,"strings_to_formulas":False,"strings_to_urls":False,"nan_inf_to_errors":True,"use_zip64":True}))
            if len(headers)>16384: raise ValueError("列数超过 XLSX 的上限")
            self.style=self.book.add_format({"bold":True,"bg_color":"#D9EEE8"})
            self.new_sheet()
        elif ext=="parquet":
            import pyarrow as pa
            import pyarrow.parquet as pq
            self.pa=pa
            mapping={"INT32":pa.int32(),"INT64":pa.int64(),"FLOAT":pa.float32(),"DOUBLE":pa.float64(),"BOOLEAN":pa.bool_()}
            self.schema=pa.schema([(h,mapping.get(t,pa.string())) for h,t in zip(headers,types)])
            if len(set(headers))!=len(headers): raise ValueError("Parquet 列名须唯一，请用 AS 为重复列命名")
            self.writer=stack.enter_context(pq.ParquetWriter(str(path),self.schema,compression="snappy"))
        else: raise ValueError("未知文件格式")

    def new_sheet(self):
        self.sheet=self.book.add_worksheet()
        self.sheet.freeze_panes(1,0)
        self.sheet.set_column(0,len(self.headers)-1,20)
        self.sheet.write_row(0,0,self.headers,self.style)
        self.index=1

    def write(self, rows, screen):
        if self.ext in ("csv","txt"):
            self.writer.writerows(rows)
        elif self.ext=="xlsx":
            for row in rows:
                if self.index>=1048576: self.new_sheet()
                values=convert(row,self.types,screen)
                values=[str(v) if isinstance(v,int) and abs(v)>=10**15 else v for v in values]
                if any(isinstance(v,str) and len(v)>32767 for v in values): raise ValueError("单元格文本超过 Excel 上限")
                self.sheet.write_row(self.index,0,values)
                self.index+=1
        else:
            values=[convert(r,self.types,screen) for r in rows]
            arrays=[self.pa.array(col,type=f.type) for col,f in zip(zip(*values),self.schema)]
            self.writer.write_table(self.pa.Table.from_arrays(arrays,schema=self.schema))


def export_file(req, progress):
    path=Path(req["destination"])
    fd,name=tempfile.mkstemp(dir=path.parent,prefix=".iotdb-",suffix=".part")
    os.close(fd)
    temp=Path(name)
    try:
        with records(req) as (headers,types,source,total), ExitStack() as stack:
            progress(0,total)
            writer=Writer(stack,temp,path.suffix.lower()[1:],headers,types)
            count=0
            while batch:=list(islice(source,1024)):
                writer.write(batch,req["mode"]=="screen")
                count+=len(batch)
                progress(count,total)
        os.replace(temp,path)
        return count
    finally:
        temp.unlink(missing_ok=True)


def export(req):
    if req["mode"] != "batch":
        count=export_file(req, lambda n,total: emit(rows=n,total=total))
        emit(done=True,rows=count,total=count)
        return
    files=req["files"]
    written=0
    for idx,item in enumerate(files):
        path=Path(item["destination"])
        path.parent.mkdir(parents=True,exist_ok=True)
        def progress(n,total):
            part=min(0.99,n/total) if total else 0
            emit(rows=written+n,total=None,fraction=(idx+part)/len(files),
                 detail=f"{idx+1}/{len(files)} · {path.stem}")
        try:
            written+=export_file(dict(req,**item,mode="contract"),progress)
        except Exception as exc:
            raise RuntimeError(f"已完成 {idx}/{len(files)} 个文件，{path.name} 导出失败：{exc}") from exc
        emit(rows=written,total=None,fraction=(idx+1)/len(files),detail=f"已完成 {idx+1}/{len(files)} 个文件")
    emit(done=True,rows=written,total=written,detail=f"{len(files)} 个文件")


if __name__=="__main__":
    try: export(json.loads(sys.stdin.buffer.read().decode("utf-8-sig")))
    except Exception as error:
        emit(error=str(error) or type(error).__name__)
        sys.exit(1)

