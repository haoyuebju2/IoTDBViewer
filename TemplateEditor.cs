using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

internal sealed class TemplateEditor {
    readonly Window win;
    readonly TemplateStore store;
    readonly List<FieldChoice> current;
    readonly ListBox templates=new ListBox(), fields=new ListBox();
    readonly TextBox name=new TextBox();
    readonly List<FieldChoice> draft=new List<FieldChoice>();
    string id;
    bool dirty,loading;
    FieldTemplate selected;
    readonly Action<List<FieldChoice>> apply;
    static Button Button(Panel panel,string text,Action action){
        var b=new Button{Content=text,Padding=new Thickness(10,4,10,4),Margin=new Thickness(0,0,5,0)};
        b.Click+=delegate{action();};panel.Children.Add(b);return b;
    }
    public TemplateEditor(Window owner,TemplateStore store,List<FieldChoice> current,Action<List<FieldChoice>> apply,bool create){
        this.store=store;this.current=current;this.apply=apply;
        win=new Window{Icon=AppBrand.Mark,Owner=owner,Title="字段模板",Width=640,Height=520,MinWidth=560,MinHeight=380,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var layout=new Grid{Margin=new Thickness(14)};win.Content=layout;
        layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(192)});
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        var left=new DockPanel{Margin=new Thickness(0,0,12,0)};layout.Children.Add(left);
        Top(left,new TextBlock{Text="已保存模板",Margin=new Thickness(0,0,0,7)});
        var leftActions=new WrapPanel{Margin=new Thickness(0,6,0,0)};DockPanel.SetDock(leftActions,Dock.Bottom);left.Children.Add(leftActions);
        Button(leftActions,"新建",()=>{if(Discard())NewDraft();}).IsEnabled=current.Count>0;
        Button(leftActions,"删除",Delete);
        left.Children.Add(templates);
        var right=new DockPanel();Grid.SetColumn(right,1);layout.Children.Add(right);
        PaneWidth.Enable(layout,120,315,"拖动调整模板列表宽度");
        Top(right,new TextBlock{Text="模板名称"});name.Margin=new Thickness(0,4,0,8);Top(right,name);
        Top(right,new TextBlock{Text="勾选要显示的字段",Margin=new Thickness(0,0,0,5)});
        var bottom=new WrapPanel{Margin=new Thickness(0,7,0,0)};DockPanel.SetDock(bottom,Dock.Bottom);right.Children.Add(bottom);
        Button(bottom,"上移",()=>Move(-1));Button(bottom,"下移",()=>Move(1));
        Button(bottom,"保存模板",()=>Save());var applyButton=Button(bottom,"应用到当前表",()=>{if(dirty || id==null){if(!Save())return;}try{apply(draft);win.DialogResult=true;}catch(Exception ex){MessageBox.Show(win,ex.Message,"应用失败");}});
        applyButton.IsEnabled=apply!=null;
        right.Children.Add(fields);
        name.TextChanged+=delegate{if(!loading)dirty=true;};
        templates.SelectionChanged+=delegate{
            if(loading)return;
            var next=templates.SelectedItem as FieldTemplate;
            if(next==null)return;
            if(!Discard()){loading=true;templates.SelectedItem=selected;loading=false;return;}
            Load(next);
        };
        win.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(!Discard())e.Cancel=true;};
        Reload(null);
        if(create || templates.Items.Count==0)NewDraft();
        else{templates.SelectedIndex=0;}
    }
    static void Top(DockPanel p,UIElement element){DockPanel.SetDock(element,Dock.Top);p.Children.Add(element);}
    bool Discard(){return !dirty || MessageBox.Show(win,"放弃尚未保存的模板修改？","字段模板",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;}
    void Reload(string target){
        loading=true;
        try{var all=store.All();templates.ItemsSource=all;selected=all.FirstOrDefault(t=>t.Id==target);templates.SelectedItem=selected;}
        finally{loading=false;}
    }
    void NewDraft(){
        loading=true;templates.SelectedIndex=-1;selected=null;loading=false;
        Load(null);
    }
    void Load(FieldTemplate t){
        loading=true;selected=t;id=t==null?null:t.Id;name.Text=t==null?"":t.Name;
        draft.Clear();
        var existing=(t==null?current:t.Fields).Select(f=>f.Copy()).ToList();
        var available=current.ToDictionary(f=>f.Key);
        foreach(var f in existing){FieldChoice known;if(available.TryGetValue(f.Key,out known))f.Label=known.Label;draft.Add(f);}
        var keys=new HashSet<string>(draft.Select(f=>f.Key));
        foreach(var f in current.Where(f=>!keys.Contains(f.Key))){var extra=f.Copy();extra.Visible=false;draft.Add(extra);}
        RefreshFields(0);loading=false;dirty=false;
        if(t==null)name.Focus();
    }
    void RefreshFields(int index){
        fields.Items.Clear();
        foreach(var choice in draft){
            var row=new ListBoxItem();
            var check=new CheckBox{Content=choice.Label,IsChecked=choice.Visible,Margin=new Thickness(2)};
            check.Click+=delegate{choice.Visible=check.IsChecked==true;fields.SelectedItem=row;dirty=true;};
            row.Content=check;fields.Items.Add(row);
        }
        if(index>=0 && index<fields.Items.Count){fields.SelectedIndex=index;fields.ScrollIntoView(fields.SelectedItem);}
    }
    void Move(int step){
        int i=fields.SelectedIndex,j=i+step;if(i<0 || j<0 || j>=draft.Count)return;
        var f=draft[i];draft.RemoveAt(i);draft.Insert(j,f);dirty=true;RefreshFields(j);
    }
    bool Save(){
        if(draft.Count==0){MessageBox.Show(win,"先打开数据预览，再从当前字段新建模板。");return false;}
        string title=name.Text.Trim();
        if(title.Length==0){MessageBox.Show(win,"请输入模板名称。");name.Focus();return false;}
        try{
            if(store.All().Any(t=>t.Id!=id && String.Equals(t.Name,title,StringComparison.OrdinalIgnoreCase))){MessageBox.Show(win,"已有同名模板，请换一个名称。");return false;}
            var template=new FieldTemplate{Id=id??Guid.NewGuid().ToString("N"),Name=title,Fields=draft.Select(f=>f.Copy()).ToList()};
            store.Save(template);id=template.Id;Reload(id);dirty=false;return true;
        }catch(Exception ex){MessageBox.Show(win,ex.Message,"保存失败");return false;}
    }
    void Delete(){
        if(id==null)return;
        if(MessageBox.Show(win,"删除模板「"+selected.Name+"」？","删除模板",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        try{store.Delete(id);dirty=false;Reload(null);if(templates.Items.Count>0)templates.SelectedIndex=0;else NewDraft();}
        catch(Exception ex){MessageBox.Show(win,ex.Message,"删除失败");}
    }
    public void Show(){win.ShowDialog();}
}
