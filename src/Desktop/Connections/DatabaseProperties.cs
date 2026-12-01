using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

internal sealed class DatabaseProperties {
    readonly Window dialog;
    readonly Profile profile;
    readonly ComboBox databases=new ComboBox{MinWidth=160,Margin=new Thickness(8,0,12,0)};
    readonly TabControl tabs=new TabControl();
    readonly TextBlock status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)};
    readonly Button count=new Button{Content="统计记录数",Margin=new Thickness(8,0,0,0)};
    readonly DataGrid grid=new DataGrid{IsReadOnly=true,CanUserAddRows=false,HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,ColumnWidth=DataGridLength.SizeToCells};
    readonly string[] ops={"properties","property_ttl","property_replicas","property_regions","property_nodes"};
    readonly CancellationTokenSource lifetime=new CancellationTokenSource();
    CancellationTokenSource request;
    bool ready;
    static readonly Dictionary<string,string> labels=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){
        {"Device","适用路径"},{"TTL(ms)","保留期限（毫秒）"},{"Database","数据库"},{"SchemaReplicationFactor","元数据副本数"},{"DataReplicationFactor","数据副本数"},
        {"TimePartitionOrigin","时间分区起点"},{"TimePartitionInterval","时间分区间隔"},{"RegionId","Region ID"},{"Type","分区类型"},{"Status","状态"},{"DataNodeId","数据节点 ID"},
        {"TsFileSize","TsFile 占用"},{"Role","副本角色"},{"NodeID","节点 ID"},{"NodeType","节点类型"},{"InternalAddress","内部地址"},{"InternalPort","内部端口"},
        {"SeriesSlotNum","序列槽数"},{"TimeSlotNum","时间槽数"},{"CreateTime","创建时间"},{"Version","版本"}
    };
    public DatabaseProperties(Window owner,Profile target,string initial){
        profile=target;
        dialog=new Window{Icon=AppBrand.Mark,Owner=owner,Title="连接属性 · "+profile.Name,Width=940,Height=520,MinWidth=540,MinHeight=320,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var body=new DockPanel{Margin=new Thickness(16)};dialog.Content=body;
        var toolbar=new WrapPanel{Margin=new Thickness(0,0,0,12)};
        toolbar.Children.Add(new TextBlock{Text=profile.Host+":"+profile.Port+"   ·   数据库",VerticalAlignment=VerticalAlignment.Center});
        toolbar.Children.Add(databases);
        var refresh=new Button{Content="刷新"};toolbar.Children.Add(refresh);toolbar.Children.Add(count);
        DockPanel.SetDock(toolbar,Dock.Top);body.Children.Add(toolbar);
        foreach(var name in new[]{"概览","保留期限 TTL","副本配置","Region 分布","集群节点"})tabs.Items.Add(new TabItem{Header=name,Padding=new Thickness(10,4,10,4)});
        tabs.SelectedIndex=0;DockPanel.SetDock(tabs,Dock.Top);body.Children.Add(tabs);
        DockPanel.SetDock(status,Dock.Bottom);body.Children.Add(status);body.Children.Add(grid);
        status.Text="正在读取数据库列表…";count.IsEnabled=false;
        dialog.Loaded+=async delegate{
            try{
                var names=await ExportJobs.Catalog(profile,"databases","",lifetime.Token);
                if(lifetime.IsCancellationRequested)return;
                databases.ItemsSource=names;
                databases.SelectedItem=names.Contains(initial)?initial:names.FirstOrDefault();
                ready=true;await Load(false);
            }catch(Exception ex){if(!lifetime.IsCancellationRequested){status.Text=ex.Message;ready=true;}}
        };
        tabs.SelectionChanged+=async delegate{if(ready)await Load(false);};
        databases.SelectionChanged+=async delegate{if(ready)await Load(false);};
        refresh.Click+=async delegate{if(ready)await Load(false);};
        count.Click+=async delegate{await Load(true);};
        dialog.Closed+=delegate{ready=false;lifetime.Cancel();lifetime.Dispose();};
    }
    async Task Load(bool records){
        if(request!=null)request.Cancel();
        var current=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);request=current;
        string db=databases.SelectedItem as string;
        string op=records?"property_rows":ops[tabs.SelectedIndex];
        count.Visibility=tabs.SelectedIndex==0?Visibility.Visible:Visibility.Collapsed;
        count.IsEnabled=false;
        if(!records)grid.ItemsSource=null;
        try{
            if(db==null && op!="property_nodes" && op!="properties"){status.Text="请选择数据库。";return;}
            status.Text=records?"正在统计记录数…":"正在读取…";
            var reply=await ExportJobs.ReadMetadata(profile,op,db,current.Token);
            if(current.IsCancellationRequested)return;
            if(records){status.Text=Strings(reply["items"]).FirstOrDefault();return;}
            var data=new DataTable();
            if(op=="properties"){
                data.Columns.Add("属性");data.Columns.Add("值");
                foreach(var line in Strings(reply["items"])){
                    var pair=line.Split(new[]{'　'},2);data.Rows.Add(pair);
                }
            }else{
                foreach(var key in Strings(reply["columns"])){
                    string title;
                    data.Columns.Add(labels.TryGetValue(key.Replace("_",""),out title)?title:key);
                }
                foreach(var row in (IEnumerable)reply["rows"])data.Rows.Add(Strings(row));
            }
            grid.ItemsSource=data.DefaultView;
            status.Text=data.Rows.Count==0?"当前范围没有返回记录。":op=="property_ttl"?"INF 表示永久保留。":op=="property_regions"?"每行对应一个 Region 副本，TsFile 占用由数据分区报告。":op=="property_nodes"?"当前连接所属集群的节点。":"";
        }catch(Exception ex){if(!current.IsCancellationRequested)status.Text="读取失败 · "+ex.Message;}
        finally{if(request==current){request=null;count.IsEnabled=db!=null;}current.Dispose();}
    }
    static string[] Strings(object value){return ((IEnumerable)value).Cast<object>().Select(Convert.ToString).ToArray();}
    public void Show(){dialog.Show();}
}
