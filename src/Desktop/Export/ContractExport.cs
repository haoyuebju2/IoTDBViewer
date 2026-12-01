using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

internal sealed class ContractExport {
    sealed class ExchangeChoice {public string Name{get;set;} public string Path{get;set;}}
    readonly Window win;
    readonly ComboBox exchange=new ComboBox(),product=new ComboBox(),contract=new ComboBox();
    readonly ComboBox scope=new ComboBox(),format=new ComboBox();
    readonly DatePicker end=new DatePicker{SelectedDate=DateTime.Today};
    readonly DatePicker day=new DatePicker{SelectedDate=DateTime.Today};
    readonly TextBlock hint=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)};
    readonly Button start=new Button{Content="选择目标目录并加入任务",Margin=new Thickness(0,8,0,0),Padding=new Thickness(10,5,10,5)};
    readonly Profile profile;
    DeviceNode[] products=new DeviceNode[0];
    int revision;
    public ContractExport(Window owner,Profile p){
        profile=p;win=new Window{Icon=AppBrand.Mark,Owner=owner,Title="行情批量导出 · "+p.Name,Width=380,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var panel=new StackPanel{Margin=new Thickness(18)};win.Content=panel;
        scope.ItemsSource=new[]{"单个合约","整个品种","整个交易所"};scope.SelectedIndex=0;
        format.ItemsSource=new[]{"csv","xlsx","txt","parquet"};format.SelectedIndex=0;
        Add(panel,"导出范围",scope);
        Add(panel,"交易所",exchange);Add(panel,"品种",product);Add(panel,"合约",contract);Add(panel,"开始交易日",day);Add(panel,"结束交易日",end);Add(panel,"格式",format);
        panel.Children.Add(hint);panel.Children.Add(start);
        exchange.DisplayMemberPath="Name";exchange.SelectedValuePath="Path";
        product.DisplayMemberPath=contract.DisplayMemberPath="Name";
        exchange.SelectionChanged+=async delegate{await LoadProducts();};
        product.SelectionChanged+=delegate{
            var item=product.SelectedItem as DeviceNode;
            contract.ItemsSource=item==null?null:item.Children.Where(n=>Tick(n)!=null).ToArray();contract.SelectedIndex=0;Ready();
        };
        contract.SelectionChanged+=delegate{Ready();};day.SelectedDateChanged+=delegate{Ready();};
        scope.SelectionChanged+=delegate{Ready();};end.SelectedDateChanged+=delegate{Ready();};
        start.Click+=delegate{
            if(end.SelectedDate<day.SelectedDate){MessageBox.Show(win,"结束交易日不能早于开始交易日。");return;}
            using(var pick=new System.Windows.Forms.FolderBrowserDialog{Description="选择导出根目录"}){
                if(pick.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return;
                try{if(Queue(pick.SelectedPath))win.Close();}
                catch(Exception ex){MessageBox.Show(win,ex.Message,"无法创建导出任务");}
            }
        };
        win.Loaded+=async delegate{
            try{
                hint.Text="正在读取交易所…";
                var dbs=await ExportJobs.Catalog(profile,"databases","");
                exchange.ItemsSource=dbs.Where(db=>db.StartsWith("root.",StringComparison.Ordinal)).Select(db=>new ExchangeChoice{Name=db.Substring(5),Path=db}).ToArray();
                hint.Text="";exchange.SelectedIndex=0;
            }catch(Exception ex){hint.Text=ex.Message;}
        };
        Ready();
    }
    static DeviceNode Tick(DeviceNode n){return n.IsDevice?n:n.Children.FirstOrDefault(c=>c.IsDevice && c.Name.Equals("tick",StringComparison.OrdinalIgnoreCase));}
    static void Add(Panel p,string title,Control field){p.Children.Add(new TextBlock{Text=title,Margin=new Thickness(0,5,0,3)});p.Children.Add(field);}
    static string Component(string name){
        if(String.IsNullOrWhiteSpace(name) || name=="." || name==".." || name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || name.EndsWith(".") || name.EndsWith(" "))
            throw new InvalidDataException("名称无法用于 Windows 路径："+name);
        return name;
    }
    bool Queue(string folder){
        int level=scope.SelectedIndex;
        var ex=(ExchangeChoice)exchange.SelectedItem;
        var chosenProduct=product.SelectedItem as DeviceNode;
        var chosenContract=contract.SelectedItem as DeviceNode;
        string first=day.SelectedDate.Value.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),last=end.SelectedDate.Value.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        var files=new List<Dictionary<string,string>>();
        foreach(var pr in products.Where(n=>level==2 || n==chosenProduct)){
            var dir=level==2?Path.Combine(folder,Component(ex.Name),Component(pr.Name)):level==1?Path.Combine(folder,Component(pr.Name)):folder;
            foreach(var c in pr.Children.Where(n=>Tick(n)!=null && (level!=0 || n==chosenContract))){
                string filename=Component(c.Name)+"_"+first+"_"+last+"."+format.SelectedItem;
                files.Add(new Dictionary<string,string>{{"device",Tick(c).Path},{"destination",Path.Combine(dir,filename)}});
            }
        }
        string label=level==2?ex.Name:level==1?chosenProduct.Name:chosenContract.Name;
        var req=ExportJobs.Credentials(profile);req["mode"]="batch";req["files"]=files;req["start"]=first;req["end"]=last;
        return ExportJobs.QueueBatch(win,label+" · "+first+" 至 "+last,folder,req,files.Select(f=>f["destination"]).ToArray());
    }
    void Ready(){
        product.IsEnabled=scope.SelectedIndex!=2;contract.IsEnabled=scope.SelectedIndex==0;
        start.IsEnabled=products.Length>0 && day.SelectedDate.HasValue && end.SelectedDate.HasValue &&
            (scope.SelectedIndex==2 || (product.SelectedItem!=null && (scope.SelectedIndex==1 || contract.SelectedItem!=null)));
    }
    async Task LoadProducts(){
        int version=++revision;products=new DeviceNode[0];product.ItemsSource=null;contract.ItemsSource=null;Ready();
        var choice=exchange.SelectedItem as ExchangeChoice;if(choice==null)return;
        string db=choice.Path;
        try{
            hint.Text="正在读取品种和合约…";var items=await ExportJobs.Catalog(profile,"objects",db);
            if(version!=revision)return;products=DeviceNode.Build(db,items,true).Where(n=>n.Children.Any(c=>Tick(c)!=null)).ToArray();
            product.ItemsSource=products;product.SelectedIndex=0;hint.Text=products.Length==0?"该数据库未找到行情合约。":"按 TradingDay 选取，包括归属该交易日的夜盘。";
        }catch(Exception ex){if(version==revision)hint.Text=ex.Message;}
    }
    public void Show(){win.Show();}
}

