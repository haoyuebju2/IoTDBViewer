using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Xml.Serialization;

internal sealed class ConnectionShell {
    public Window Window {get;private set;}
    readonly ListBox profiles;
    readonly TabControl tabs=new TabControl();
    readonly StackPanel empty=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
    readonly Dictionary<TabItem,Studio> pages=new Dictionary<TabItem,Studio>();
    bool selecting;
    public ConnectionShell(){
        Window=Studio.Layout();
        profiles=(ListBox)Window.FindName("Profiles");
        var root=(Grid)Window.Content;
        root.Children.RemoveAt(1);
        var body=new Grid {Margin=new Thickness(6,5,6,4)};
        Grid.SetColumn(body,1); root.Children.Add(body); var icon=new TextBlock{FontFamily=new FontFamily("Segoe MDL2 Assets"),Text="\uE968",FontSize=28,Foreground=new SolidColorBrush(Color.FromRgb(88,81,174)),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
        empty.Children.Add(new Border{Width=64,Height=64,CornerRadius=new CornerRadius(20),Background=new SolidColorBrush(Color.FromRgb(233,230,249)),HorizontalAlignment=HorizontalAlignment.Center,Child=icon});
        empty.Children.Add(new TextBlock{Text="打开连接",FontSize=21,FontWeight=FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,14,0,4)});
        empty.Children.Add(new TextBlock{Text="双击左侧连接，浏览数据库和行情。",Foreground=Brushes.DimGray});
        body.Children.Add(empty); body.Children.Add(tabs);
        PaneWidth.Enable(root,125,440,"拖动调整连接栏宽度");
        tabs.Background=Brushes.Transparent; tabs.BorderThickness=new Thickness(0); tabs.Padding=new Thickness(0);
        tabs.SelectionChanged+=delegate(object sender,SelectionChangedEventArgs e){
            if(e.OriginalSource!=tabs || selecting)return;
            SyncSelection();
        };
        profiles.SelectionChanged+=delegate {
            if(selecting)return;
            var tab=TabFor(profiles.SelectedItem as SavedConnection);
            if(tab!=null)tabs.SelectedItem=tab;
        };
        profiles.PreviewMouseRightButtonUp+=delegate(object sender,System.Windows.Input.MouseButtonEventArgs e){
            var item=ItemsControl.ContainerFromElement(profiles,e.OriginalSource as DependencyObject) as ListBoxItem;
            if(item==null)return;
            var profile=(SavedConnection)item.Content;
            var menu=new ContextMenu{PlacementTarget=item};
            var props=new MenuItem{Header="连接属性…"};
            props.Click+=delegate{
                var tab=TabFor(profile);
                new DatabaseProperties(Window,profile.Config,tab==null?null:pages[tab].CurrentDatabase).Show();
            };
            menu.Items.Add(props);menu.IsOpen=true;e.Handled=true;
        };
        profiles.MouseDoubleClick+=delegate(object sender,System.Windows.Input.MouseButtonEventArgs e){
            if(e.ChangedButton!=System.Windows.Input.MouseButton.Left)return;
            var item=ItemsControl.ContainerFromElement(profiles,e.OriginalSource as DependencyObject) as ListBoxItem;
            if(item==null)return;
            e.Handled=true;
            var profile=(SavedConnection)item.Content;
            var tab=TabFor(profile);
            if(tab!=null && profile.Connected){
                if(MessageBox.Show(Window,"断开连接「"+profile.Name+"」并关闭该工作页？","断开连接",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)CloseTab(tab);
            }else Open(profile);
        };
        ((Button)Window.FindName("Manage")).Click+=delegate {Manage();};
        ((Button)Window.FindName("Local")).Click+=delegate {
            var file=new Microsoft.Win32.OpenFileDialog {Filter="数据文件 (*.csv;*.tsv)|*.csv;*.tsv"};
            if(file.ShowDialog(Window)==true)OpenFile(file.FileName);
        };
        ((Button)Window.FindName("Sql")).Click+=delegate {
            var profile=profiles.SelectedItem as SavedConnection;
            if(profile==null){MessageBox.Show(Window,"请先选择左侧连接。");return;}
            var tab=TabFor(profile);
            new SqlWorkbench(Window,profile,tab==null?null:pages[tab]).Show();
        };
        ((Button)Window.FindName("Library")).Click+=delegate {
            Studio active;
            if(tabs.SelectedItem!=null && pages.TryGetValue((TabItem)tabs.SelectedItem,out active) && active.HasFields){active.Templates(false);return;}
            try{
                string home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"IoTDBViewer");
                new TemplateEditor(Window,new TemplateStore(home),new List<FieldChoice>(),null,false).Show();
            }catch(Exception ex){MessageBox.Show(Window,ex.Message,"字段模板");}
        };
        ((Button)Window.FindName("Jobs")).Click+=delegate {ExportJobs.Show();};
        ((Button)Window.FindName("ContractExport")).Click+=delegate {
            var selected=profiles.SelectedItem as SavedConnection;
            if(selected==null){MessageBox.Show(Window,"请先选择左侧的行情连接。");return;}
            if(selected.Config.Model!="树模型"){MessageBox.Show(Window,"按合约导出使用行情树模型。表模型可通过 SQL 导出。");return;}
            new ContractExport(Window,selected.Config).Show();
        };
        Window.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){
            if(ExportJobs.Running){e.Cancel=true;ExportJobs.Show();MessageBox.Show(Window,"后台仍有导出任务，完成后即可退出。");}
        };
        Window.AllowDrop=true;
        Window.Drop+=delegate(object sender,DragEventArgs e){
            if(e.Data.GetDataPresent(DataFormats.FileDrop)){
                var files=(string[])e.Data.GetData(DataFormats.FileDrop);
                foreach(string path in files)OpenFile(path);
            }
        };
        Window.Closed+=delegate {foreach(var page in pages.Values)page.Close();};
        Reload();
    }
    static bool SameSettings(Profile a,Profile b){
        return a.Host==b.Host && a.Port==b.Port && a.User==b.User && a.Secret==b.Secret && a.Model==b.Model && a.Name==b.Name;
    }
    void Reload(){
        string directory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"IoTDBViewer","connections");
        var all=new List<SavedConnection>();
        if(Directory.Exists(directory)){
            var serializer=new XmlSerializer(typeof(Profile));
            foreach(var path in Directory.GetFiles(directory,"*.xml")){
                try{using(var stream=File.OpenRead(path))all.Add(new SavedConnection{Config=(Profile)serializer.Deserialize(stream)});}
                catch(Exception ex){MessageBox.Show(Window,ex.Message,"无法加载连接配置");}
            }
        }
        selecting=true;
        foreach(var pair in pages.ToList()){
            var old=pair.Value.Selected;
            if(old!=null && !all.Any(c=>c.Config.Id==old.Config.Id && SameSettings(c.Config,old.Config)))CloseTab(pair.Key);
        }
        profiles.ItemsSource=all.Select(c=>{var tab=TabFor(c);return tab==null?c:pages[tab].Selected;}).OrderBy(c=>c.Name).ToList();
        selecting=false;SyncSelection();
    }
    void SyncSelection(){
        bool wasSelecting=selecting;
        selecting=true;
        var tab=tabs.SelectedItem as TabItem;
        var profile=tab!=null && pages.ContainsKey(tab)?pages[tab].Selected:null;
        profiles.SelectedItem=profile==null?null:profiles.Items.Cast<SavedConnection>().FirstOrDefault(c=>c.Config.Id==profile.Config.Id);
        tabs.Visibility=pages.Count==0?Visibility.Collapsed:Visibility.Visible;
        empty.Visibility=pages.Count==0?Visibility.Visible:Visibility.Collapsed;
        selecting=wasSelecting;
    }
    sealed class Owner:System.Windows.Forms.IWin32Window{
        public IntPtr Handle{get;private set;} public Owner(IntPtr handle){Handle=handle;}
    }
    void Manage(){
        var selected=profiles.SelectedItem as SavedConnection;
        string id=selected==null?null:selected.Config.Id;
        using(var dialog=new Viewer()){
            dialog.SelectById(id);
            dialog.ShowDialog(new Owner(new WindowInteropHelper(Window).Handle));
            id=dialog.SelectedId;
        }
        Reload();
        var target=profiles.Items.Cast<SavedConnection>().FirstOrDefault(c=>c.Config.Id==id);
        if(target!=null)profiles.SelectedItem=target;
    }
    TabItem TabFor(SavedConnection profile){
        if(profile==null)return null;
        return pages.FirstOrDefault(p=>p.Value.Selected!=null && p.Value.Selected.Config.Id==profile.Config.Id).Key;
    }
    async void Open(SavedConnection profile){
        var existing=TabFor(profile);
        if(existing!=null){
            tabs.SelectedItem=existing;
            if(!profile.Connected)await pages[existing].Connect();
            return;
        }
        var page=AddTab(profile,profile.Name);
        await page.Connect();
    }
    void OpenFile(string path){AddTab(null,Path.GetFileName(path)).OpenLocal(path);}
    Studio AddTab(SavedConnection profile,string name){
        var page=new Studio(Window,profile);
        var tab=new TabItem {Content=page.Content};
        var header=new StackPanel {Orientation=Orientation.Horizontal};
        header.Children.Add(new TextBlock{Text=name,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,8,0)});
        var close=new Button {Content="×",Padding=new Thickness(5,0,5,1),Background=Brushes.Transparent,ToolTip="关闭工作页并断开此连接"};
        close.Click+=delegate(object sender,RoutedEventArgs e){e.Handled=true;CloseTab(tab);};
        header.Children.Add(close);tab.Header=header;
        pages.Add(tab,page);tabs.Items.Add(tab);tabs.SelectedItem=tab;SyncSelection();
        return page;
    }
    void CloseTab(TabItem tab){
        var page=pages[tab];pages.Remove(tab);page.Close();
        tabs.Items.Remove(tab);tab.Content=null;
        SyncSelection();
    }
}
