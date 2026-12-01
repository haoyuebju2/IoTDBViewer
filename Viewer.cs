using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Serialization;
using Wpf = System.Windows.Controls;
using System.Windows.Forms.Integration;

public class Profile {
    public string Id, Name, Host, User, Model, Secret;
    public int Port;
    [XmlIgnore] public string DisplayName {get{return Name;}}
    [XmlIgnore] public string Endpoint {get{return Host+":"+Port;}}
    public override string ToString() { return Name; }
}

public class Viewer : Form {
    readonly string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IoTDBViewer", "connections");
    readonly Wpf.ListBox list;
    readonly Wpf.TextBox name,host,user,port;
    readonly Wpf.PasswordBox password;
    readonly Wpf.ComboBox model;
    readonly Wpf.TextBlock status;
    readonly Wpf.Button remove;
    readonly XmlSerializer serializer = new XmlSerializer(typeof(Profile));
    bool switching, dirty;
    Profile current;
    int revision;

    public Viewer() {
        Icon=AppBrand.Icon;
        Text = "IoTDB Viewer · 连接管理"; Font = new Font("Microsoft YaHei UI", 10);
        AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterParent;
        using(var graphics=CreateGraphics()){
            float scale=graphics.DpiX/96f;
            ClientSize=new Size((int)(840*scale),(int)(478*scale));
            MinimumSize=new Size((int)(690*scale),(int)(410*scale));
        }
        Wpf.Grid root;
        using(var stream=typeof(Viewer).Assembly.GetManifestResourceStream("ConnectionManager.xaml"))
            root=(Wpf.Grid)System.Windows.Markup.XamlReader.Load(stream);
        var surface=new ElementHost{Dock=DockStyle.Fill,Child=root};Controls.Add(surface);
        list=(Wpf.ListBox)root.FindName("Profiles");name=(Wpf.TextBox)root.FindName("NameField");
        host=(Wpf.TextBox)root.FindName("HostField");port=(Wpf.TextBox)root.FindName("PortField");user=(Wpf.TextBox)root.FindName("UserField");
        password=(Wpf.PasswordBox)root.FindName("PasswordField");model=(Wpf.ComboBox)root.FindName("ModelField");
        status=(Wpf.TextBlock)root.FindName("Status");
        model.ItemsSource=new[]{"树模型","表模型"};
        foreach(var field in new[]{name,host,port,user})field.TextChanged+=Changed;
        model.SelectionChanged+=Changed;password.PasswordChanged+=Changed;
        Func<string,Wpf.Button> button=id=>(Wpf.Button)root.FindName(id);
        button("Add").Click+=delegate{if(Discard()){SelectProfile(null);name.Focus();}};
        button("Import").Click+=delegate{ImportProfiles();};
        button("Export").Click+=delegate{
            if(list.Items.Count==0){MessageBox.Show(this,"先保存一条连接即可导出。");return;}
            ProfileTransfer.Export(this,list.Items.Cast<Profile>(),current);
        };
        button("Save").Click+=delegate{SaveProfile();};
        var probe=button("Probe");probe.Click+=async delegate{
            string address=host.Text.Trim(); int number,version=revision;
            if(!ReadPort(out number))return;
            if(address.Length==0) {status.Text="请填写服务器地址。"; return;}
            probe.IsEnabled=false; status.Text="正在测试 TCP 端口…";
            try { using(var tcp=new TcpClient()) {
                var task=tcp.ConnectAsync(address,number);
                if(await Task.WhenAny(task,Task.Delay(3500))!=task) throw new TimeoutException("端口连接超时");
                await task; if(version==revision) status.Text="端口可达，尚未验证数据库身份。";
            }} catch(Exception e) {if(version==revision) status.Text=e.Message;} finally {probe.IsEnabled=true;}
        };
        remove=button("Remove"); remove.Click += delegate {
            if(current==null || MessageBox.Show("删除本机连接配置「"+current.Name+"」？","删除配置",MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
            try {File.Delete(FileFor(current)); switching=true; list.Items.Remove(current); switching=false; SelectProfile(null);}
            catch(Exception e){Error(e);}
        };

        Directory.CreateDirectory(folder);
        foreach(string path in Directory.GetFiles(folder,"*.xml").OrderBy(x=>x)) {
            try {using(var stream=File.OpenRead(path)) {
                var p=(Profile)serializer.Deserialize(stream);
                Guid.ParseExact(p.Id,"N");
                if(!String.Equals(FileFor(p),path,StringComparison.OrdinalIgnoreCase) || p.Port<1 || p.Port>65535) throw new InvalidDataException("配置无效");
                list.Items.Add(p);
            }} catch(Exception e){MessageBox.Show(path+Environment.NewLine+e.Message,"读取配置失败");}
        }
        list.SelectionChanged += delegate {
            if(switching) return;
            if(Discard()) SelectProfile(list.SelectedItem as Profile);
            else {switching=true; list.SelectedItem=current; switching=false;}
        };
        SelectProfile(list.Items.Count==0?null:(Profile)list.Items[0]);
        FormClosing += delegate(object sender,FormClosingEventArgs e){e.Cancel=!Discard();};
    }

    void ImportProfiles(){
        using(var file=new OpenFileDialog{Filter=ProfileTransfer.Filter}){
            if(file.ShowDialog(this)!=DialogResult.OK)return;
            try{
                var pack=ProfileTransfer.Open(file.FileName);
                string phrase=pack.Encrypted?ProfileTransfer.Phrase(this):null;
                if(pack.Encrypted && phrase==null)return;
                var incoming=ProfileTransfer.Decode(pack,phrase);
                if(!Discard())return;
                var names=new HashSet<string>(list.Items.Cast<Profile>().Select(p=>p.Name),StringComparer.OrdinalIgnoreCase);
                int added=0,skipped=0;Profile last=null;
                foreach(var p in incoming){
                    string original=p.Name;int suffix=2;
                    while(names.Contains(p.Name)){
                        var old=list.Items.Cast<Profile>().First(x=>String.Equals(x.Name,p.Name,StringComparison.OrdinalIgnoreCase));
                        if(old.Host==p.Host && old.Port==p.Port && old.User==p.User && old.Model==p.Model &&
                            (String.IsNullOrEmpty(p.Secret) || EqualSecrets(old.Secret,p.Secret)))break;
                        p.Name=original+" ("+(suffix++)+")";
                    }
                    if(!names.Add(p.Name)){skipped++;continue;}
                    string path=FileFor(p),temp=path+".tmp";
                    try{using(var stream=File.Create(temp))serializer.Serialize(stream,p);File.Move(temp,path);}
                    finally{if(File.Exists(temp))File.Delete(temp);}
                    list.Items.Add(p);last=p;added++;
                }
                if(last!=null)SelectProfile(last);
                status.Text="已导入 "+added+" 个连接，跳过 "+skipped+" 个重复项。";
            }catch(Exception ex){Error(ex);}
        }
    }
    static bool EqualSecrets(string a,string b){
        if(String.IsNullOrEmpty(a) || String.IsNullOrEmpty(b))return a==b;
        try{return ProtectedData.Unprotect(Convert.FromBase64String(a),null,DataProtectionScope.CurrentUser)
            .SequenceEqual(ProtectedData.Unprotect(Convert.FromBase64String(b),null,DataProtectionScope.CurrentUser));}
        catch(CryptographicException){return false;}
    }
    public string SelectedId {get{return current==null?null:current.Id;}}
    public void SelectById(string id){var p=list.Items.Cast<Profile>().FirstOrDefault(x=>x.Id==id); if(p!=null)SelectProfile(p);}
    bool ReadPort(out int value){
        if(int.TryParse(port.Text,out value) && value>=1 && value<=65535)return true;
        status.Text="RPC 端口请输入 1 至 65535 的整数。";return false;
    }
    void Changed(object sender,EventArgs e){ if(!switching){dirty=true; revision++; status.Text="有未保存的更改";} }
    bool Discard(){return !dirty || MessageBox.Show("放弃未保存的更改？","连接配置",MessageBoxButtons.YesNo)==DialogResult.Yes;}
    static void Error(Exception e){MessageBox.Show(e.Message,"操作失败");}
    string FileFor(Profile p){return Path.Combine(folder,p.Id+".xml");}
    void SelectProfile(Profile p){
        switching=true; revision++; list.SelectedItem=p; current=p; remove.IsEnabled=p!=null;
        name.Text=p==null?"":p.Name; host.Text=p==null?"localhost":p.Host; port.Text=(p==null?6667:p.Port).ToString();
        user.Text=p==null?"":p.User; model.SelectedItem=p==null?"树模型":p.Model;
        password.Clear(); status.Text=p==null?"填写连接信息后点击保存。":"已载入连接配置";
        try {if(p!=null && !String.IsNullOrEmpty(p.Secret)) password.Password=Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(p.Secret),null,DataProtectionScope.CurrentUser));}
        catch(Exception){status.Text="密码解密失败，请重新输入后保存。";}
        switching=false; dirty=false;
    }
    void SaveProfile(){
        int number;if(!ReadPort(out number))return;
        var p=new Profile {Id=current==null?Guid.NewGuid().ToString("N"):current.Id, Name=name.Text.Trim(),Host=host.Text.Trim(),Port=number,User=user.Text.Trim(),Model=(string)model.SelectedItem};
        if(p.Name=="" || p.User=="" || Uri.CheckHostName(p.Host)==UriHostNameType.Unknown){status.Text="请填写连接名称、有效的主机名或 IP 地址，以及用户名。"; return;}
        if(list.Items.Cast<Profile>().Any(x=>x.Id!=p.Id && String.Equals(x.Name,p.Name,StringComparison.OrdinalIgnoreCase))){status.Text="连接名称已存在，请换一个名称。"; return;}
        string file=FileFor(p), temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            p.Secret=password.Password.Length==0?"":Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(password.Password),null,DataProtectionScope.CurrentUser));
            using(var stream=File.Create(temp)) serializer.Serialize(stream,p);
            if(current==null) File.Move(temp,file); else File.Replace(temp,file,null);
            switching=true; if(current!=null) list.Items.Remove(current); list.Items.Add(p); SelectProfile(p); status.Text="连接已保存到本机。";
        } catch(Exception e){Error(e);} finally {if(File.Exists(temp)) File.Delete(temp);}
    }
    [STAThread] public static void Main(){Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false); Application.Run(new Workspace());}
}


