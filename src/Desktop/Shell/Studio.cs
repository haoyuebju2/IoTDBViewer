using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Xml.Serialization;
using Microsoft.VisualBasic.FileIO;

public sealed class SavedConnection : System.ComponentModel.INotifyPropertyChanged {
    public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
    bool connected,connecting;
    public bool Connecting {
        get{return connecting;}
        set{
            if(connecting==value)return;
            connecting=value;
            var notify=PropertyChanged;
            if(notify!=null){
                notify(this,new System.ComponentModel.PropertyChangedEventArgs("Connecting"));
                notify(this,new System.ComponentModel.PropertyChangedEventArgs("StateText"));
                notify(this,new System.ComponentModel.PropertyChangedEventArgs("StatusLine"));
            }
        }
    }
    public string StatusLine {get{return Connecting?"连接中…":Endpoint;}}
    public bool Connected {
        get{return connected;}
        set{
            if(connected==value)return;
            connected=value;
            var notify=PropertyChanged;
            if(notify!=null){
                notify(this,new System.ComponentModel.PropertyChangedEventArgs("Connected"));
                notify(this,new System.ComponentModel.PropertyChangedEventArgs("StateText"));
            }
        }
    }
    public string StateText {get{return Connecting?"正在连接 "+Endpoint:Connected?"已连接 · 双击断开":"未连接 · 双击连接";}}
    public Profile Config {get;set;}
    public string Name {get{return Config.Name;}}
    public string Endpoint {get{return Config.Host+" · "+Config.Port;}}
}

public class Studio {
    readonly Window window;
    readonly TreeView objects;
    DeviceNode SelectedNode {get{return objects.SelectedItem as DeviceNode;}}
    string DevicePath {get{return SelectedNode!=null && SelectedNode.IsDevice?SelectedNode.Path:null;}}
    readonly ComboBox databases;
    readonly DataGrid grid;
    readonly ColumnOrder columnOrder;
    readonly Button prev, next;
    readonly List<string[]> cached=new List<string[]>();
    Process worker;
    readonly Window owner;
    bool closed;
    public FrameworkElement Content {get;private set;}
    public SavedConnection Selected {get;private set;}
    TextFieldParser reader;
    readonly System.Collections.ObjectModel.ObservableCollection<string[]> liveRows=new System.Collections.ObjectModel.ObservableCollection<string[]>();
    bool hasMore;
    int page;
    int[] numericColumns=new int[0];
    string[] columnTypes;
    int timeColumn=-1;
    string timePrecision;
    string currentFile;
    readonly Dictionary<string,HashSet<string>> hiddenFields=new Dictionary<string,HashSet<string>>();
    string fieldScope;
    ContextMenu fieldMenu;
    bool busy, changing, showObjectSchema;
    static readonly string Home=AppDomain.CurrentDomain.BaseDirectory;
    T Find<T>(string name) where T:FrameworkElement {return (T)window.FindName(name);}
    void Label(string name,string value){Find<TextBlock>(name).Text=value;}
    internal static Window Layout(){
        using(var s=typeof(Studio).Assembly.GetManifestResourceStream("Studio.xaml")){
            var layout=(Window)XamlReader.Load(s);
            layout.Icon=AppBrand.Mark;
            ((System.Windows.Controls.Image)layout.FindName("BrandMark")).Source=AppBrand.Mark;
            return layout;
        }
    }
    public Studio(Window host,SavedConnection connection){
        owner=host; Selected=connection; window=Layout();
        objects=Find<TreeView>("Objects"); databases=Find<ComboBox>("Databases");
        grid=Find<DataGrid>("Data"); columnOrder=new ColumnOrder(grid); prev=Find<Button>("Prev"); next=Find<Button>("Next");
        databases.SelectionChanged+=async delegate {if(!changing && !busy && databases.SelectedItem!=null)await LoadRemote("objects");};
        objects.SelectedItemChanged+=async delegate {
            if(changing || busy)return;
            if(DevicePath==null){ClearPreview();UpdateSchemaActions();Label("EmptyText","展开分组，选择设备查看数据");return;}
            if(!changing && !busy && DevicePath!=null){
                Find<TextBox>("Predicate").Clear();
                await LoadRemote(showObjectSchema?"object_schema":"preview");
            }
        };
        Find<Button>("ApplyFilter").Click+=async delegate {await LoadRemote("preview");};
        Find<TextBox>("Predicate").KeyDown+=async delegate(object sender,System.Windows.Input.KeyEventArgs e){
            if(e.Key==System.Windows.Input.Key.Enter && !busy && DevicePath!=null){
                e.Handled=true; await LoadRemote("preview");
            }
        };
        Find<Button>("Properties").Click+=delegate {ShowProperties();};
        Find<Button>("DatabaseSchema").Click+=async delegate {await LoadRemote("database_schema");};
        Find<Button>("ObjectSchema").Click+=async delegate {await LoadRemote("object_schema");};
        Find<Button>("PreviewRows").Click+=async delegate {await LoadRemote("preview");};
        Find<Button>("ExportRows").Click+=delegate {ExportRows();};
        Find<Button>("Fields").Click+=delegate {OpenFieldMenu();};
        Find<Button>("Folder").Click+=delegate {if(currentFile!=null)Process.Start("explorer.exe","/select,\""+currentFile+"\"");};
        prev.Click+=delegate {if(page>0){page--;Render();}};
        next.Click+=async delegate {if(grid.ItemsSource==liveRows)await AppendPage();else{page++;Render();}};
        grid.LoadingRow+=delegate(object sender,DataGridRowEventArgs e){
            e.Row.Header=(page*100+e.Row.GetIndex()+1).ToString();
        };
        grid.PreviewMouseWheel+=delegate(object sender,System.Windows.Input.MouseWheelEventArgs e){
            if(e.Delta<0)CheckScrollAfterInput();
        };
        grid.PreviewKeyDown+=delegate(object sender,System.Windows.Input.KeyEventArgs e){
            if(e.Key==System.Windows.Input.Key.Down || e.Key==System.Windows.Input.Key.PageDown || e.Key==System.Windows.Input.Key.End)CheckScrollAfterInput();
        };
        grid.AddHandler(System.Windows.Controls.Primitives.ScrollBar.ScrollEvent,new System.Windows.Controls.Primitives.ScrollEventHandler(
            delegate(object sender,System.Windows.Controls.Primitives.ScrollEventArgs e){
                var bar=e.OriginalSource as System.Windows.Controls.Primitives.ScrollBar;
                if(bar!=null && bar.Orientation==Orientation.Vertical && e.ScrollEventType!=System.Windows.Controls.Primitives.ScrollEventType.ThumbTrack)
                    CheckScrollAfterInput();
            }),true);
        var root=(Grid)window.Content;
        Content=(FrameworkElement)root.Children[1];
        root.Children.Remove(Content);
        Content.Margin=new Thickness(4,4,4,4);
        SelectConnection();
    }
    internal IEnumerable<string> SqlHints(){
        var items=new List<string>();
        foreach(var db in databases.Items)items.Add(db.ToString());
        if(DevicePath!=null)items.Add(DevicePath);
        foreach(var col in grid.Columns)items.Add(((TextBlock)col.Header).Text);
        return items;
    }
    internal string ExampleSql(){
        if(DevicePath==null)return "SHOW DATABASES;";
        string target=DevicePath;
        if(Selected.Config.Model=="表模型")target="\""+((string)databases.SelectedItem).Replace("\"","\"\"")+"\".\""+target.Replace("\"","\"\"")+"\"";
        return "SELECT * FROM "+target+" ORDER BY time ASC LIMIT 100;";
    }
    internal void PrepareSql(){CatalogVisible(false);Label("EmptyText","运行 SQL 后显示结果");}
    internal async Task RunSql(string sql){
        if(busy || closed)return;
        busy=true;ClearPreview();Label("EmptyText","正在执行查询…");Label("Hint","正在执行 SQL…");
        try{
            var result=await Task.Run(()=>Request(Selected.Config,"sql","","",sql));
            if(closed)return;
            if(result.ContainsKey("error"))throw new IOException(Convert.ToString(result["error"]));
            SetupColumns(Strings(result["columns"]),Strings(result["column_types"]),null,"sql");
            timePrecision=result["timestamp_precision"] as string;
            grid.ItemsSource=liveRows;prev.Visibility=Visibility.Collapsed;next.Content="再加载 100 条";
            AddRows(result);Label("TableTitle","查询结果");Label("Hint",Selected.Endpoint);
        }catch(Exception ex){if(!closed){Label("Hint",ex.Message);Label("EmptyText","查询未完成");}}
        finally{busy=false;if(closed)CloseWorker();}
    }
    public async Task Connect(){
        if(closed || busy || Selected==null || Selected.Connecting)return;
        Selected.Connecting=true;
        try{await LoadRemote("databases");}
        finally{if(!closed)Selected.Connecting=false;}
    }
    public void Close(){
        closed=true; if(Selected!=null){Selected.Connecting=false;Selected.Connected=false;}
        if(reader!=null)reader.Dispose();
        if(!busy)CloseWorker(); window.Close();
    }
    void CloseWorker(){
        if(worker==null)return;
        try {if(!worker.HasExited)worker.StandardInput.Close();}finally{worker.Dispose();worker=null;}
    }
    void ClearPreview(){
        if(reader!=null){reader.Dispose();reader=null;}
        if(fieldMenu!=null){fieldMenu.IsOpen=false;fieldMenu=null;}
        Find<Button>("ExportRows").Visibility=Visibility.Collapsed;
        Find<Button>("Fields").Visibility=Visibility.Collapsed;
        hasMore=false;liveRows.Clear();prev.Visibility=Visibility.Visible;next.Content="下一页";
        page=0; cached.Clear(); currentFile=null; grid.ItemsSource=null; grid.Columns.Clear();
        grid.Visibility=Visibility.Collapsed; Find<StackPanel>("Empty").Visibility=Visibility.Visible;
        Find<Button>("Folder").Visibility=Visibility.Collapsed; prev.IsEnabled=next.IsEnabled=false;
        Find<TextBlock>("TableTitle").ToolTip=null; Label("TableTitle","数据预览"); Label("Status",""); Label("EmptyText","选择设备或表查看记录");
    }
    void CatalogVisible(bool visible){
        Find<WrapPanel>("SchemaActions").Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        UpdateSchemaActions();
        Find<GridSplitter>("CatalogSplitter").Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        Find<Border>("Catalog").Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        var catalog=(ColumnDefinition)window.FindName("CatalogWidth");
        catalog.MinWidth=visible?100:0;
        if(!visible)catalog.Width=new GridLength(0);
        else if(catalog.Width.Value==0)catalog.Width=new GridLength(154);
    }
    void UpdateSchemaActions(){
        Find<DockPanel>("FilterBar").Visibility=DevicePath!=null && Selected!=null?Visibility.Visible:Visibility.Collapsed;
        Find<Button>("Properties").IsEnabled=Selected!=null && Selected.Connected;
        Find<Button>("DatabaseSchema").IsEnabled=databases.SelectedItem!=null;
        Find<Button>("ObjectSchema").IsEnabled=Find<Button>("PreviewRows").IsEnabled=DevicePath!=null;
    }
    internal string CurrentDatabase {get{return databases.SelectedItem as string;}}
    void ShowProperties(){new DatabaseProperties(owner,Selected.Config,CurrentDatabase).Show();}
    void SelectConnection(){
        showObjectSchema=false;
        changing=true; databases.ItemsSource=null; objects.ItemsSource=null; changing=false;
        ClearPreview(); CatalogVisible(true);
        var c=Selected;
        Label("ObjectsLabel",c!=null && c.Config.Model=="表模型"?"数据表":"设备");
        Label("EmptyText",c==null?"请先添加连接":"双击左侧连接加载数据库");
        Label("Hint",c==null?"添加一个 IoTDB 连接以浏览数据库。":c.Config.Model+"   /   "+c.Endpoint+"   /   "+c.Config.User);
    }
    async Task LoadRemote(string op){
        if(busy || Selected==null)return;
        busy=true;
        var c=Selected.Config;
        var db=databases.SelectedItem as string; var obj=DevicePath;
        string predicate=op=="preview"?Find<TextBox>("Predicate").Text:"";
        SetNavigationEnabled(false);
        ClearPreview();
        changing=true;
        if(op=="databases")databases.ItemsSource=null;
        if(op=="databases" || op=="objects")objects.ItemsSource=null;
        changing=false;
        bool schema=op=="database_schema" || op=="object_schema";
        if(schema || op=="preview")showObjectSchema=schema;
        Label("Hint",schema?"正在读取结构元数据…":op=="preview"?"正在按时间升序读取前 100 条…":op=="databases"?"正在连接 "+c.Host+":"+c.Port+"，加载数据库列表…":"正在读取目录…");
        try {
            Dictionary<string,object> result;
            try{result=await Task.Run(()=>Request(c,op,db,obj,predicate));}
            catch{if(!closed)Selected.Connected=false;throw;}
            if(closed)return;
            Selected.Connected=result.ContainsKey("connected")?Convert.ToBoolean(result["connected"]):!result.ContainsKey("error");
            if(result.ContainsKey("error"))throw new IOException(Convert.ToString(result["error"]));
            if(schema || op=="preview"){
                string device=!schema && c.Model=="树模型"?obj:null;
                SetupColumns(Strings(result["columns"]),Strings(result["column_types"]),device,op+"\0"+db+"\0"+obj);
                timePrecision=result["timestamp_precision"] as string;
                if(schema){
                    foreach(var row in ReadRows(result))cached.Add(row);
                    Render();
                }else{
                    grid.ItemsSource=liveRows;
                    prev.Visibility=Visibility.Collapsed;next.Content="再加载 100 条";
                    AddRows(result);
                }
                string target=op=="database_schema"?db:SelectedNode.Name;
                Label("TableTitle",target+(schema?" · 结构":""));
                Find<TextBlock>("TableTitle").ToolTip=op=="database_schema"?db:obj;
                Label("Hint",schema?"已读取结构 · "+cached.Count+" 条":"按时间升序 · "+obj);
            }else{
                var items=((System.Collections.IEnumerable)result["items"]).Cast<string>().ToList();
                changing=true; if(op=="databases")databases.ItemsSource=items; else objects.ItemsSource=DeviceNode.Build(db,items,c.Model=="树模型"); changing=false;
                Label("Hint",items.Count==0?"该账号在所选范围内没有可浏览的对象。":op=="databases"?"已连接。选择数据库后可浏览其中的设备或表。":"点击「全库结构」查看所有字段，或选择左侧对象。");
            }
        }catch(Exception ex){Label("Hint","读取失败 · "+ex.Message);}
        finally{changing=false; busy=false;SetNavigationEnabled(true);UpdateSchemaActions();if(closed)CloseWorker();}
    }
    IEnumerable<string[]> ReadRows(Dictionary<string,object> result){
        foreach(var record in (System.Collections.IEnumerable)result["rows"]){
            var row=Strings(record);
            FormatRow(row);
            yield return row;
        }
    }
    void AddRows(Dictionary<string,object> result){
        foreach(var row in ReadRows(result))liveRows.Add(row);
        hasMore=Convert.ToBoolean(result["more"]);
        next.IsEnabled=hasMore;
        Label("Status","已加载 "+liveRows.Count.ToString("N0")+" 条 · "+(hasMore?"滚到底部继续加载":"已到末尾"));
    }
    bool scrollCheckQueued;
    ScrollViewer GridScroll(){
        return grid.Template==null?null:grid.Template.FindName("DG_ScrollViewer",grid) as ScrollViewer;
    }
    void CheckScrollAfterInput(){
        if(scrollCheckQueued || busy || closed || !hasMore || grid.ItemsSource!=liveRows)return;
        scrollCheckQueued=true;
        grid.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle,new Action(async delegate{
            scrollCheckQueued=false;
            var view=GridScroll();
            if(view!=null && view.ScrollableHeight>0 && view.VerticalOffset>=view.ScrollableHeight-0.01)await AppendPage();
        }));
    }
    async Task AppendPage(){
        if(busy || closed || !hasMore || grid.ItemsSource!=liveRows)return;
        busy=true;SetNavigationEnabled(false);next.IsEnabled=false;
        Label("Status","正在加载下 100 条…");
        var profile=Selected.Config;
        try{
            var result=await Task.Run(()=>Request(profile,"more","","",""));
            if(closed)return;
            Selected.Connected=Convert.ToBoolean(result["connected"]);
            if(result.ContainsKey("error"))throw new IOException(Convert.ToString(result["error"]));
            var view=GridScroll();
            double offset=view==null?0:view.VerticalOffset;
            AddRows(result);
            if(view!=null)view.ScrollToVerticalOffset(offset);
        }catch(Exception ex){
            hasMore=false;
            if(!closed){Selected.Connected=false;Label("Status","续读失败 · "+ex.Message+" 点击「数据预览」重新查询。");}
        }finally{
            busy=false;SetNavigationEnabled(true);UpdateSchemaActions();if(closed)CloseWorker();
        }
    }
    void SetNavigationEnabled(bool enabled){
        foreach(var name in new[]{"Profiles","Manage","Local","Catalog","SchemaActions","ApplyFilter"})
            Find<FrameworkElement>(name).IsEnabled=enabled;
    }
    Dictionary<string,object> Request(Profile c,string op,string db,string obj,string predicate){
        var json=new JavaScriptSerializer{MaxJsonLength=int.MaxValue};
        string secret=string.IsNullOrEmpty(c.Secret)?"":Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(c.Secret),null,DataProtectionScope.CurrentUser));
        var request=new {host=c.Host,port=c.Port,user=c.User,password=secret,model=c.Model,op=op,database=db, @object=obj,filter=predicate};
        string python=Path.Combine(Home,@"runtime\python.exe");
        if(!File.Exists(python))python=Path.Combine(Home,@".venv\Scripts\python.exe");
        var start=new ProcessStartInfo(python,"-I -B \""+Path.Combine(Home,"workers","rpc_reader.py")+"\""){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8
        };
        if(worker==null || worker.HasExited){
            if(worker!=null)worker.Dispose();
            start.Arguments+=" --serve";
            worker=Process.Start(start);
            worker.BeginErrorReadLine();
        }
        try {
            var bytes=Encoding.UTF8.GetBytes(json.Serialize(request)+"\n");
            worker.StandardInput.BaseStream.Write(bytes,0,bytes.Length);
            worker.StandardInput.BaseStream.Flush();
            var response=worker.StandardOutput.ReadLineAsync();
            if(!response.Wait(90000))throw new TimeoutException("服务器响应超时");
            if(string.IsNullOrEmpty(response.Result))throw new IOException("读取组件已退出，请重试。");
            return json.Deserialize<Dictionary<string,object>>(response.Result);
        }catch{
            if(!worker.HasExited)worker.Kill();
            worker.Dispose();worker=null;throw;
        }
    }
    public void OpenLocal(string path){
        try{LoadFile(path);CatalogVisible(false);
            Label("Hint",path);}
        catch(Exception ex){MessageBox.Show(owner,ex.Message,"打开文件失败");}
    }
    void LoadFile(string path){
        string ext=Path.GetExtension(path).ToLowerInvariant();
        if(ext!=".csv" && ext!=".tsv")throw new InvalidDataException("请选择 CSV 或 TSV 文件。");
        var parser=new TextFieldParser(path,Encoding.UTF8,true);
        try{
            parser.SetDelimiters(ext==".tsv"?"\t":",");parser.TrimWhiteSpace=false;
            var headers=parser.ReadFields();if(headers==null)throw new InvalidDataException("文件缺少表头");
            ClearPreview(); reader=parser; parser=null; currentFile=path;
            timePrecision=null;
            string[] types=null;
            string metadata=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)),"source.json");
            if(Path.GetFileName(path)=="raw.csv" && File.Exists(metadata)){
                try{
                    var source=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(metadata));
                    object typeList;
                    if(source!=null && source.TryGetValue("column_types",out typeList) && typeList is System.Collections.IList)
                        types=((System.Collections.IList)typeList).Cast<string>().ToArray();
                    object precision;
                    if(source!=null && source.TryGetValue("timestamp_precision",out precision))timePrecision=precision as string;
                }catch(ArgumentException){}catch(IOException){}catch(InvalidOperationException){}
            }
            SetupColumns(headers,types,null,Path.GetFullPath(path));
            Label("TableTitle",Path.GetFileName(path));Find<Button>("Folder").Visibility=Visibility.Visible;
            Render();
        }finally{if(parser!=null)parser.Dispose();}
    }
    static string[] Strings(object array){
        return ((System.Collections.IEnumerable)array).Cast<string>().Select(value=>value??"").ToArray();
    }
    void SetupColumns(string[] headers,string[] types,string device,string scope){
        timeColumn=Array.FindIndex(headers,h=>String.Equals(h.Trim(),"Time",StringComparison.OrdinalIgnoreCase));
        columnTypes=types;
        Find<Button>("ExportRows").Visibility=Visibility.Visible;
        numericColumns=Enumerable.Range(0,headers.Length).Where(i=>i!=timeColumn
            && !IdentifierColumn.IsMatch(headers[i].Split('.').Last().Trim('`'))
            && (types==null || types.Length!=headers.Length || NumericTypes.Contains(types[i]))).ToArray();
        fieldScope=scope;
        HashSet<string> hidden;
        hiddenFields.TryGetValue(fieldScope,out hidden);
        var occurrences=new Dictionary<string,int>();
        for(int i=0;i<headers.Length;i++){
            string full=headers[i];
            string caption=device!=null && full.StartsWith(device+".",StringComparison.Ordinal)?full.Substring(device.Length+1):full;
            var header=new TextBlock {Text=caption,ToolTip=full,TextTrimming=TextTrimming.CharacterEllipsis};
            int occurrence;
            occurrences.TryGetValue(full,out occurrence);
            occurrences[full]=occurrence+1;
            string key=full+"\0"+occurrence;
            header.Tag=key;
            grid.Columns.Add(new DataGridTextColumn {Header=header,Visibility=hidden!=null && hidden.Contains(key)?Visibility.Collapsed:Visibility.Visible,ClipboardContentBinding=new Binding("["+i+"]"),Binding=new Binding("["+i+"]"),MinWidth=80,MaxWidth=440});
        }
        columnOrder.Load(hidden==null);
        Find<Button>("Fields").Visibility=Visibility.Visible; UpdateFieldCount();
        grid.Visibility=Visibility.Visible; Find<StackPanel>("Empty").Visibility=Visibility.Collapsed;
    }
    void ExportRows(){
        var visible=grid.Columns.Where(c=>c.Visibility==Visibility.Visible).OrderBy(c=>c.DisplayIndex).ToArray();
        if(visible.Length==0){MessageBox.Show(owner,"请先勾选要导出的字段。");return;}
        var indices=visible.Select(c=>grid.Columns.IndexOf(c)).ToArray();
        var headers=visible.Select(c=>((TextBlock)c.Header).Text).ToArray();
        var types=indices.Select(i=>columnTypes!=null && i<columnTypes.Length && i!=timeColumn && (numericColumns.Contains(i) || columnTypes[i]=="BOOLEAN")?columnTypes[i]:"STRING").ToArray();
        var snapshot=((IEnumerable<string[]>)grid.ItemsSource).ToArray();
        var rows=snapshot.Select(row=>indices.Select(i=>row[i]).ToArray());
        string filename=Find<TextBlock>("TableTitle").Text;
        if(DevicePath!=null && grid.ItemsSource==liveRows && snapshot.Length>0){
            int trading=grid.Columns.ToList().FindIndex(col=>((TextBlock)col.Header).Text.Equals("TradingDay",StringComparison.OrdinalIgnoreCase));
            var dates=snapshot.Select(row=>trading>=0?row[trading]:timeColumn>=0?row[timeColumn]:String.Empty)
                .Select(v=>v.Length>=10?v.Substring(0,10):v).Where(v=>v.Length>0).OrderBy(v=>v,StringComparer.Ordinal).ToArray();
            var parts=DevicePath.Split('.');
            filename=parts.Length>=2 && parts.Last().Equals("tick",StringComparison.OrdinalIgnoreCase)?parts[parts.Length-2]:parts.Last();
            if(dates.Length>0)filename+="_"+dates.First()+"_"+dates.Last();
        }
        ExportJobs.Choose(owner,filename,new Dictionary<string,object>{{"mode","screen"},{"headers",headers},{"types",types},{"rows",rows}});
    }
    void UpdateFieldCount(){
        Find<Button>("Fields").Content=String.Format("显示字段 {0}/{1}",grid.Columns.Count(c=>c.Visibility==Visibility.Visible),grid.Columns.Count);
    }
    void ToggleField(DataGridColumn column,bool visible){
        var key=(string)((TextBlock)column.Header).Tag;
        HashSet<string> hidden;
        if(!hiddenFields.TryGetValue(fieldScope,out hidden)){
            hidden=new HashSet<string>(grid.Columns.Where(c=>c.Visibility!=Visibility.Visible).Select(c=>(string)((TextBlock)c.Header).Tag),StringComparer.Ordinal);
            hiddenFields.Add(fieldScope,hidden);
        }
        if(visible)hidden.Remove(key);else hidden.Add(key);
        column.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        UpdateFieldCount();
    }
    public bool HasFields {get{return grid.Columns.Count>0;}}
    public void Templates(bool create){
        try{
            string home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"IoTDBViewer");
            new TemplateEditor(owner,new TemplateStore(home),columnOrder.Snapshot(),fields=>columnOrder.UseTemplate(fields,ToggleField),create).Show();
        }catch(Exception ex){MessageBox.Show(owner,ex.Message,"字段模板");}
    }
    void OpenFieldMenu(){
        var menu=new ContextMenu {PlacementTarget=Find<Button>("Fields"),Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,MaxHeight=420,MinWidth=180,MaxWidth=450};
        var all=new MenuItem {Header="显示全部",StaysOpenOnClick=true};
        var none=new MenuItem {Header="全部不选",StaysOpenOnClick=true};
        var choices=new List<MenuItem>();
        var edit=new MenuItem {Header="保存为新模板…"};
        var manage=new MenuItem {Header="管理字段模板…"};
        manage.Click+=delegate {Templates(false);};
        var reset=new MenuItem {Header="恢复默认顺序"};
        edit.Click+=delegate {Templates(true);};
        reset.Click+=delegate {columnOrder.Reset();};
        menu.Items.Add(all);menu.Items.Add(none);menu.Items.Add(edit);menu.Items.Add(manage);menu.Items.Add(reset);menu.Items.Add(new Separator());
        foreach(var column in grid.Columns.OrderBy(c=>c.DisplayIndex)){
            var header=(TextBlock)column.Header;
            var item=new MenuItem {Header=header.Text.Replace("_","__"),ToolTip=header.ToolTip,
                IsCheckable=true,IsChecked=column.Visibility==Visibility.Visible,StaysOpenOnClick=true};
            item.Checked+=delegate {ToggleField(column,true);};
            item.Unchecked+=delegate {ToggleField(column,false);};
            choices.Add(item);menu.Items.Add(item);
        }
        all.Click+=delegate {foreach(var item in choices)item.IsChecked=true;};
        none.Click+=delegate {foreach(var item in choices)item.IsChecked=false;};
        fieldMenu=menu;menu.IsOpen=true;
    }
    static readonly HashSet<string> NumericTypes=new HashSet<string>{"INT32","INT64","FLOAT","DOUBLE"};
    static readonly System.Text.RegularExpressions.Regex IdentifierColumn=new System.Text.RegularExpressions.Regex(
        @"(?:(?:Time|Date|Day|Code|Symbol|Contract|Identifier)$|^id$|(?-i:ID|Id)$|_id$)",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    static readonly System.Text.RegularExpressions.Regex NumberPattern=new System.Text.RegularExpressions.Regex(
        @"^([+-]?)(0|[1-9][0-9]*)(?:\.([0-9]+))?(?:[eE]([+-]?[0-9]+))?$",System.Text.RegularExpressions.RegexOptions.Compiled);
    internal static string DisplayNumber(string value){
        var match=NumberPattern.Match(value);
        if(!match.Success)return value;
        int exponent=0;
        if(match.Groups[4].Success && (!int.TryParse(match.Groups[4].Value,out exponent) || exponent < -350 || exponent > 350))return value;
        string whole=match.Groups[2].Value, digits=whole+match.Groups[3].Value;
        int point=whole.Length+exponent;
        string fraction;
        if(point<=0){whole="0";fraction=new string('0',-point)+digits;}
        else if(point>=digits.Length){whole=digits+new string('0',point-digits.Length);fraction="";}
        else{whole=digits.Substring(0,point);fraction=digits.Substring(point);}
        whole=whole.TrimStart('0');if(whole.Length==0)whole="0";
        fraction=fraction.TrimEnd('0');
        var output=new StringBuilder();
        if(match.Groups[1].Value=="-" && (whole!="0" || fraction.Length>0))output.Append('-');
        for(int i=0;i<whole.Length;i++){
            if(i>0 && (whole.Length-i)%3==0)output.Append(',');
            output.Append(whole[i]);
        }
        if(fraction.Length>0)output.Append('.').Append(fraction);
        return output.ToString();
    }
    internal static string DisplayTime(string value,string precision){
        const string format="yyyy-MM-dd HH:mm:ss";
        var culture=System.Globalization.CultureInfo.InvariantCulture;
        var zone=TimeSpan.FromHours(8);
        long stamp;
        if(long.TryParse(value,System.Globalization.NumberStyles.Integer,culture,out stamp)){
            int digits=value.Trim().TrimStart('-','+').Length;
            long divisor;
            switch(precision){
                case "ns":divisor=1000000000;break;
                case "us":divisor=1000000;break;
                case "ms":divisor=1000;break;
                default:divisor=digits>16?1000000000:digits>13?1000000:digits>10?1000:1;break;
            }
            long seconds=stamp/divisor;
            if(stamp%divisor<0)seconds--;
            try{return DateTimeOffset.FromUnixTimeSeconds(seconds).ToOffset(zone).ToString(format,culture);}
            catch(ArgumentOutOfRangeException){return value;}
        }
        var iso=System.Text.RegularExpressions.Regex.Match(value.Trim(),
            @"^(\d{4}-\d{2}-\d{2})[T ](\d{2}:\d{2}:\d{2})(?:\.\d+)?(Z|[+-]\d{2}:\d{2})?$");
        if(!iso.Success)return value;
        var offset=iso.Groups[3].Value;
        string text=iso.Groups[1].Value+"T"+iso.Groups[2].Value+(offset==""?"+08:00":offset);
        DateTimeOffset parsed;
        return DateTimeOffset.TryParse(text,culture,System.Globalization.DateTimeStyles.None,out parsed)
            ?parsed.ToOffset(zone).ToString(format,culture):value;
    }
    void FormatRow(string[] row){
        foreach(int column in numericColumns)row[column]=DisplayNumber(row[column]);
        if(timeColumn>=0)row[timeColumn]=DisplayTime(row[timeColumn],timePrecision);
    }
    void Render(){
        int offset=page*100;
        string warning="";
        try {
            while(reader!=null && cached.Count<offset+101 && !reader.EndOfData){
                var row=reader.ReadFields();if(row.Length!=grid.Columns.Count)throw new InvalidDataException("第 "+(cached.Count+1)+" 条数据列数与表头不一致");
                FormatRow(row);
                cached.Add(row);
            }
            if(reader!=null && reader.EndOfData){reader.Dispose();reader=null;}
        }catch(Exception ex){if(reader!=null)reader.Dispose();reader=null;warning="   ·   读取中止："+ex.Message;}
        var rows=cached.Skip(offset).Take(100).ToList();grid.ItemsSource=rows;prev.IsEnabled=page>0;next.IsEnabled=cached.Count>offset+100;
        Label("Status",(rows.Count==0?"0 条记录":String.Format("第 {0} 页   ·   {1:N0} – {2:N0} 条",page+1,offset+1,offset+rows.Count))+"   ·   "+grid.Columns.Count+" 列"+warning);
    }
    [STAThread]public static void Main(){System.Windows.Forms.Application.EnableVisualStyles();var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
        app.Resources=Layout().Resources;
        var shell=new ConnectionShell();app.MainWindow=shell.Window;app.Run(shell.Window);}
}



