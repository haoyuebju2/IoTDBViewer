using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Web.Script.Serialization;

internal sealed class SqlEntry{
    public string Name{get;set;}
    public string Sql{get;set;}
    public string Id{get;set;}
    public override string ToString(){return Name;}
}
internal sealed class SqlWorkbench{
    readonly Window window;
    readonly TextBox editor=new TextBox(),name=new TextBox();
    readonly ListBox saved=new ListBox(), suggestions=new ListBox();
    readonly Popup popup=new Popup{Placement=PlacementMode.Bottom,StaysOpen=false,AllowsTransparency=true};
    readonly Studio results;
    readonly string directory;
    readonly HashSet<string> words=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,Task<string[]>> children=new Dictionary<string,Task<string[]>>(StringComparer.Ordinal);
    readonly System.Threading.CancellationTokenSource lifetime=new System.Threading.CancellationTokenSource();
    readonly TextBlock completionHint=new TextBlock{Margin=new Thickness(8,4,0,0),Foreground=Brushes.SlateGray};
    readonly Profile connection;
    int completionVersion;
    bool changing,executing;
    readonly Button run;
    public SqlWorkbench(Window owner,SavedConnection profile,Studio browser){
        connection=profile.Config;
        window=new Window{Icon=AppBrand.Mark,Title="SQL 工作区 · "+profile.Name+" · "+profile.Config.Model,Owner=owner,Width=990,Height=670,MinWidth=720,MinHeight=500,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        directory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"IoTDBViewer","sql",Guid.Parse(profile.Config.Id).ToString("N"));
        string keywords="SELECT|FROM|WHERE|AND|OR|ORDER BY|ASC|DESC|LIMIT|OFFSET|AS|COUNT(|SUM(|AVG(|SHOW DATABASES|time";
        keywords+=profile.Config.Model=="表模型"?"|SHOW TABLES|DESCRIBE|MIN(|MAX(":"|SHOW DEVICES|SHOW TIMESERIES|root.|MIN_VALUE(|MAX_VALUE(";
        foreach(string word in keywords.Split('|'))words.Add(word);
        if(browser!=null)foreach(string word in browser.SqlHints())words.Add(word);
        var root=new Grid{Margin=new Thickness(10)};window.Content=root;
        root.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(170)});root.ColumnDefinitions.Add(new ColumnDefinition());
        var left=new DockPanel{Margin=new Thickness(0,0,8,0)};root.Children.Add(left);
        var heading=new TextBlock{Text="已保存 SQL",FontWeight=FontWeights.SemiBold,Margin=new Thickness(4)};
        DockPanel.SetDock(heading,Dock.Top);left.Children.Add(heading);
        var actions=new WrapPanel();DockPanel.SetDock(actions,Dock.Bottom);left.Children.Add(actions);
        ButtonFor(actions,"新建",()=>{saved.SelectedIndex=-1;SetText("","");editor.Focus();});
        ButtonFor(actions,"删除",Delete);
        left.Children.Add(saved);
        var right=new DockPanel();Grid.SetColumn(right,1);root.Children.Add(right);
        PaneWidth.Enable(root,110,400,"拖动调整 SQL 列表宽度");
        var bar=new WrapPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,2,0,6)};
        DockPanel.SetDock(bar,Dock.Top);right.Children.Add(bar);
        name.Width=140;name.ToolTip="保存名称";bar.Children.Add(name);
        ButtonFor(bar,"保存 SQL",Save);run=ButtonFor(bar,"执行  Ctrl+Enter",async delegate{await Execute();});
        ButtonFor(bar,"导出完整 SQL",delegate{
            if(String.IsNullOrWhiteSpace(editor.Text))return;
            var req=ExportJobs.Credentials(profile.Config);req["mode"]="sql";req["sql"]=editor.Text;
            ExportJobs.Choose(window,String.IsNullOrWhiteSpace(name.Text)?"SQL查询":name.Text.Trim(),req);
        });
        completionHint.Text=KeyHelp;bar.Children.Add(completionHint);
        editor.Height=120;editor.FontFamily=new FontFamily("Consolas");editor.FontSize=15;editor.AcceptsReturn=true;editor.Padding=new Thickness(8);editor.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;editor.HorizontalScrollBarVisibility=ScrollBarVisibility.Auto;
        var editArea=new DockPanel();
        var gutter=new Canvas{Width=37,ClipToBounds=true,Background=Brushes.WhiteSmoke,IsHitTestVisible=false};
        DockPanel.SetDock(gutter,Dock.Left);editArea.Children.Add(gutter);editArea.Children.Add(editor);
        DockPanel.SetDock(editArea,Dock.Top);right.Children.Add(editArea);
        bool pending=false;
        Action redraw=delegate{
            if(pending)return;
            pending=true;
            editor.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(delegate{
                pending=false;
                if(!editor.IsLoaded)return;
                gutter.Children.Clear();
                int first=editor.GetFirstVisibleLineIndex(),last=editor.GetLastVisibleLineIndex();
                if(first<0)return;
                gutter.Width=Math.Max(37,editor.LineCount.ToString().Length*10+12);
                for(int i=first;i<=last && i<editor.LineCount;i++){
                    var rect=editor.GetRectFromCharacterIndex(editor.GetCharacterIndexFromLineIndex(i));
                    if(rect.IsEmpty)continue;
                    var number=new TextBlock{Text=(i+1).ToString(),FontFamily=editor.FontFamily,FontSize=editor.FontSize,Foreground=Brushes.SlateGray};
                    Canvas.SetRight(number,6);Canvas.SetTop(number,rect.Top);gutter.Children.Add(number);
                }
            }));
        };
        editor.Loaded+=delegate{redraw();};editor.TextChanged+=delegate{redraw();};
        editor.SizeChanged+=delegate{redraw();};
        editor.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler(delegate{redraw();}));
        results=new Studio(window,new SavedConnection{Config=profile.Config});results.PrepareSql();right.Children.Add(results.Content);
        popup.PlacementTarget=editor;popup.Child=suggestions;suggestions.MinWidth=200;suggestions.MaxHeight=160;suggestions.Background=Brushes.White;
        suggestions.PreviewMouseLeftButtonUp+=delegate{if(suggestions.SelectedItem!=null)Accept();};
        editor.TextChanged+=delegate{
            if(changing)return;
            editor.Dispatcher.BeginInvoke(new Action(delegate{if(!changing && editor.IsKeyboardFocusWithin)Complete(false);}));
        };
        editor.PreviewKeyDown+=Key;
        saved.SelectionChanged+=delegate{if(!changing && saved.SelectedItem!=null){var item=(SqlEntry)saved.SelectedItem;SetText(item.Name,item.Sql);}};
        window.Closed+=delegate{completionVersion++;lifetime.Cancel();lifetime.Dispose();popup.IsOpen=false;results.Close();};
        SetText("",browser==null?"SHOW DATABASES;":browser.ExampleSql());Reload(null);
    }
    static Button ButtonFor(Panel p,string label,Action action){
        var b=new Button{Content=label,Margin=new Thickness(4,0,0,0),Padding=new Thickness(8,3,8,3)};
        b.Click+=delegate{action();};p.Children.Add(b);return b;
    }
    void SetText(string title,string sql){
        changing=true;popup.IsOpen=false;name.Text=title;editor.Text=sql;editor.CaretIndex=sql.Length;changing=false;
    }
    void Reload(string id){
        try{
            var entries=new List<SqlEntry>();
            if(Directory.Exists(directory))foreach(var path in Directory.GetFiles(directory,"*.json")){
                var e=new JavaScriptSerializer().Deserialize<SqlEntry>(File.ReadAllText(path));
                if(e!=null && e.Id==Path.GetFileNameWithoutExtension(path) && e.Sql!=null)entries.Add(e);
            }
            changing=true;saved.ItemsSource=entries.OrderBy(e=>e.Name).ToList();saved.SelectedItem=entries.FirstOrDefault(e=>e.Id==id);
        }catch(Exception ex){MessageBox.Show(window,ex.Message,"读取 SQL 列表失败");}finally{changing=false;}
    }
    void Save(){
        string title=name.Text.Trim(),sql=editor.Text.Trim();
        if(title.Length==0 || sql.Length==0){MessageBox.Show(window,"请填写名称和 SQL。");return;}
        var old=saved.SelectedItem as SqlEntry;
        if(saved.Items.Cast<SqlEntry>().Any(e=>e!=old && String.Equals(title,e.Name,StringComparison.OrdinalIgnoreCase))){MessageBox.Show(window,"名称已存在。");return;}
        var item=new SqlEntry{Id=old==null?Guid.NewGuid().ToString("N"):old.Id,Name=title,Sql=sql};
        string path=Path.Combine(directory,item.Id+".json"),temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{Directory.CreateDirectory(directory);File.WriteAllText(temp,new JavaScriptSerializer().Serialize(item));
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);Reload(item.Id);}
        catch(Exception ex){MessageBox.Show(window,ex.Message,"保存失败");}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    void Delete(){
        var item=saved.SelectedItem as SqlEntry;
        if(item==null || MessageBox.Show(window,"删除已保存的「"+item.Name+"」？","删除 SQL",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        try{File.Delete(Path.Combine(directory,item.Id+".json"));Reload(null);SetText("","");}catch(Exception ex){MessageBox.Show(window,ex.Message);}
    }
    Match Prefix(){return Regex.Match(editor.Text.Substring(0,editor.CaretIndex),@"[\w.]+$");}
    const string KeyHelp="Tab 接受补全   ·   ↑ ↓ 切换已保存语句";
    async void Complete(bool force){
        int version=++completionVersion;
        string prefix=Prefix().Value;
        int caret=editor.CaretIndex;
        completionHint.Text=KeyHelp;
        if(!force && prefix.Length==0){popup.IsOpen=false;return;}
        IEnumerable<string> candidates=words;
        if(connection.Model=="树模型" && (prefix=="root" || prefix.StartsWith("root.",StringComparison.Ordinal))){
            int dot=prefix.LastIndexOf('.');
            string parent=dot<0?"root":prefix.Substring(0,dot);
            Task<string[]> fetch;
            if(!children.TryGetValue(parent,out fetch)){
                fetch=ExportJobs.Catalog(connection,"path_children",parent,lifetime.Token);
                children[parent]=fetch;
            }
            if(!fetch.IsCompleted){popup.IsOpen=false;completionHint.Text="正在读取 "+parent+" 的下级节点…";}
            try{candidates=await fetch;}
            catch(Exception ex){
                Task<string[]> cached;
                if(children.TryGetValue(parent,out cached) && cached==fetch)children.Remove(parent);
                if(version==completionVersion){completionHint.Text="补全失败 · "+ex.Message;popup.IsOpen=false;}
                return;
            }
            if(version!=completionVersion || caret!=editor.CaretIndex || prefix!=Prefix().Value || !editor.IsKeyboardFocusWithin)return;
            completionHint.Text=KeyHelp;
        }
        var items=candidates.Where(w=>w.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) && !String.Equals(w,prefix,StringComparison.OrdinalIgnoreCase)).OrderBy(w=>w).Take(30).ToList();
        suggestions.ItemsSource=items;suggestions.SelectedIndex=items.Count>0?0:-1;
        var rect=editor.GetRectFromCharacterIndex(editor.CaretIndex);
        if(!rect.IsEmpty){popup.Placement=PlacementMode.Relative;popup.HorizontalOffset=rect.Left;popup.VerticalOffset=rect.Bottom+2;}
        popup.IsOpen=items.Count>0 && editor.IsKeyboardFocusWithin;
    }
    void Accept(){
        var choice=suggestions.SelectedItem as string;if(choice==null)return;
        var prefix=Prefix();int start=editor.CaretIndex-prefix.Length;
        changing=true;editor.Select(start,prefix.Length);editor.SelectedText=choice;editor.CaretIndex=start+choice.Length;changing=false;
        popup.IsOpen=false;editor.Focus();
    }
    async Task Execute(){
        if(executing)return;popup.IsOpen=false;executing=true;run.IsEnabled=false;
        try{await results.RunSql(editor.Text);foreach(string word in results.SqlHints())words.Add(word);}
        finally{executing=false;run.IsEnabled=true;}
    }
    async void Key(object sender,KeyEventArgs e){
        bool ctrl=Keyboard.Modifiers==ModifierKeys.Control;
        if(ctrl && e.Key==System.Windows.Input.Key.Enter){e.Handled=true;await Execute();return;}
        if(ctrl && e.Key==System.Windows.Input.Key.Space){e.Handled=true;Complete(true);return;}
        if(ctrl && e.Key==System.Windows.Input.Key.S){e.Handled=true;Save();return;}
        if(e.Key==System.Windows.Input.Key.Escape){completionVersion++;completionHint.Text=KeyHelp;popup.IsOpen=false;return;}
        if(popup.IsOpen && e.Key==System.Windows.Input.Key.Tab){e.Handled=true;Accept();return;}
        if(e.Key!=System.Windows.Input.Key.Up && e.Key!=System.Windows.Input.Key.Down)return;
        int step=e.Key==System.Windows.Input.Key.Up?-1:1;
        if(!ctrl && popup.IsOpen){e.Handled=true;suggestions.SelectedIndex=Math.Max(0,Math.Min(suggestions.Items.Count-1,suggestions.SelectedIndex+step));suggestions.ScrollIntoView(suggestions.SelectedItem);return;}
        if(!ctrl && (e.Key==System.Windows.Input.Key.Up?editor.GetLineIndexFromCharacterIndex(editor.CaretIndex)>0:editor.GetLineIndexFromCharacterIndex(editor.CaretIndex)<editor.LineCount-1))return;
        if(saved.Items.Count==0)return;
        e.Handled=true;int i=saved.SelectedIndex;
        saved.SelectedIndex=i<0?(step<0?saved.Items.Count-1:0):Math.Max(0,Math.Min(saved.Items.Count-1,i+step));
        saved.ScrollIntoView(saved.SelectedItem);
    }
    public void Show(){window.Show();editor.Focus();}
}
