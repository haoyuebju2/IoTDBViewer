using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Drawing;

internal sealed class SharedProfile {
    public string Name,Host,User,Model,Password;
    public int Port;
}
internal sealed class ConnectionPackage {
    public string Format="IoTDBViewer.connections";
    public int Version=1;
    public bool Encrypted;
    public List<SharedProfile> Connections;
    public string Salt,IV,Payload,Mac;
}

internal static class ProfileTransfer {
    public const string Filter="IoTDB 连接包 (*.iotconn)|*.iotconn";
    static JavaScriptSerializer Json(){return new JavaScriptSerializer{MaxJsonLength=4*1024*1024};}
    static byte[] RandomBytes(int size){var data=new byte[size];using(var rng=RandomNumberGenerator.Create())rng.GetBytes(data);return data;}
    static byte[] Keys(string phrase,byte[] salt){
        using(var kdf=new Rfc2898DeriveBytes(phrase,salt,200000,HashAlgorithmName.SHA256))return kdf.GetBytes(64);
    }
    static byte[] Tag(byte[] keys,byte[] salt,byte[] iv,byte[] payload){
        using(var h=new HMACSHA256(keys.Skip(32).ToArray()))return h.ComputeHash(salt.Concat(iv).Concat(payload).ToArray());
    }
    public static void Write(string file,IEnumerable<Profile> profiles,string phrase){
        var entries=profiles.Select(p=>new SharedProfile{Name=p.Name,Host=p.Host,Port=p.Port,User=p.User,Model=p.Model,
            Password=phrase!=null && !String.IsNullOrEmpty(p.Secret)?Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(p.Secret),null,DataProtectionScope.CurrentUser)):null}).ToList();
        if(entries.Count==0)throw new InvalidDataException("请勾选至少一个连接。");
        var pack=new ConnectionPackage{Encrypted=phrase!=null};
        if(phrase==null)pack.Connections=entries;
        else{
            if(phrase.Length<8)throw new InvalidDataException("连接包口令至少需要 8 个字符。");
            byte[] salt=RandomBytes(16),keys=Keys(phrase,salt);
            using(var aes=Aes.Create()){
                aes.Key=keys.Take(32).ToArray();aes.GenerateIV();
                byte[] plain=Encoding.UTF8.GetBytes(Json().Serialize(entries));
                byte[] cipher;using(var enc=aes.CreateEncryptor())cipher=enc.TransformFinalBlock(plain,0,plain.Length);
                Array.Clear(plain,0,plain.Length);
                pack.Salt=Convert.ToBase64String(salt);pack.IV=Convert.ToBase64String(aes.IV);pack.Payload=Convert.ToBase64String(cipher);
                pack.Mac=Convert.ToBase64String(Tag(keys,salt,aes.IV,cipher));
            }
            Array.Clear(keys,0,keys.Length);
        }
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(temp,Json().Serialize(pack));if(File.Exists(file))File.Replace(temp,file,null);else File.Move(temp,file);}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    public static ConnectionPackage Open(string path){
        if(new FileInfo(path).Length>4*1024*1024)throw new InvalidDataException("连接包过大。");
        var p=Json().Deserialize<ConnectionPackage>(File.ReadAllText(path));
        if(p==null || p.Format!="IoTDBViewer.connections" || p.Version!=1)throw new InvalidDataException("不支持的连接包格式。");
        return p;
    }
    public static List<Profile> Decode(ConnectionPackage pack,string phrase){
        var entries=pack.Connections;
        if(pack.Encrypted){
            byte[] salt=Convert.FromBase64String(pack.Salt),iv=Convert.FromBase64String(pack.IV),cipher=Convert.FromBase64String(pack.Payload);
            if(salt.Length!=16 || iv.Length!=16)throw new InvalidDataException("连接包损坏。");
            byte[] keys=Keys(phrase,salt),actual=Tag(keys,salt,iv,cipher),expected=Convert.FromBase64String(pack.Mac);
            int mismatch=expected.Length==actual.Length?0:1;
            for(int i=0;i<Math.Min(expected.Length,actual.Length);i++)mismatch|=actual[i]^expected[i];
            if(mismatch!=0)throw new InvalidDataException("口令错误或连接包已损坏。");
            using(var aes=Aes.Create()){
                aes.Key=keys.Take(32).ToArray();aes.IV=iv;
                using(var dec=aes.CreateDecryptor()){
                    byte[] bytes=dec.TransformFinalBlock(cipher,0,cipher.Length);
                    entries=Json().Deserialize<List<SharedProfile>>(Encoding.UTF8.GetString(bytes));Array.Clear(bytes,0,bytes.Length);
                }
            }
            Array.Clear(keys,0,keys.Length);
        }
        if(entries==null || entries.Count==0)throw new InvalidDataException("连接包中没有连接。");
        return entries.Select(e=>{
            if(e==null || String.IsNullOrWhiteSpace(e.Name) || String.IsNullOrWhiteSpace(e.User) || Uri.CheckHostName(e.Host)==UriHostNameType.Unknown || e.Port<1 || e.Port>65535 || (e.Model!="树模型" && e.Model!="表模型"))throw new InvalidDataException("连接包中的地址、账号或模型无效。");
            return new Profile{Id=Guid.NewGuid().ToString("N"),Name=e.Name,Host=e.Host,Port=e.Port,User=e.User,Model=e.Model,
                Secret=pack.Encrypted && !String.IsNullOrEmpty(e.Password)?Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(e.Password),null,DataProtectionScope.CurrentUser)):""};
        }).ToList();
    }
    public static string Phrase(Form owner){
        using(var d=new Form{Icon=AppBrand.Icon,Text="输入连接包口令",Width=350,Height=145,StartPosition=FormStartPosition.CenterParent,Font=owner.Font}){
            var box=new TextBox{Dock=DockStyle.Top,UseSystemPasswordChar=true};
            var ok=new Button{Text="导入",Dock=DockStyle.Bottom,DialogResult=DialogResult.OK};
            d.Padding=new Padding(12);d.Controls.Add(box);d.Controls.Add(ok);d.AcceptButton=ok;
            return d.ShowDialog(owner)==DialogResult.OK?box.Text:null;
        }
    }
    public static void Export(Form owner,IEnumerable<Profile> available,Profile selected){
        using(var d=new Form{Icon=AppBrand.Icon,Text="导出已保存的连接",Width=420,Height=440,Font=owner.Font,StartPosition=FormStartPosition.CenterParent,Padding=new Padding(12)}){
            var list=new CheckedListBox{Dock=DockStyle.Fill,CheckOnClick=true};
            foreach(var p in available)list.Items.Add(p,p==selected);
            var include=new CheckBox{Text="包含数据库密码（用连接包口令加密）",Dock=DockStyle.Bottom,Height=36};
            var pass=new TextBox{Dock=DockStyle.Bottom,UseSystemPasswordChar=true,Enabled=false};
            var label=new Label{Text="连接包口令（至少 8 个字符）",Dock=DockStyle.Bottom,Height=24,Enabled=false};
            include.CheckedChanged+=delegate{label.Enabled=pass.Enabled=include.Checked;};
            var ok=new Button{Text="选择导出位置…",Dock=DockStyle.Bottom,Height=36};
            ok.Click+=delegate{
                if(list.CheckedItems.Count==0 || (include.Checked && pass.Text.Length<8)){MessageBox.Show(d,"请勾选连接；包含密码时请填写至少 8 个字符的口令。");return;}
                using(var file=new SaveFileDialog{Filter=Filter,FileName="IoTDB连接.iotconn",DefaultExt="iotconn"}){
                    if(file.ShowDialog(d)!=DialogResult.OK)return;
                    try{Write(file.FileName,list.CheckedItems.Cast<Profile>(),include.Checked?pass.Text:null);d.DialogResult=DialogResult.OK;}
                    catch(Exception ex){MessageBox.Show(d,ex.Message,"导出失败");}
                }
            };
            d.Controls.Add(list);d.Controls.Add(include);d.Controls.Add(label);d.Controls.Add(pass);d.Controls.Add(ok);d.ShowDialog(owner);
        }
    }
}
