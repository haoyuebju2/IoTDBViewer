using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;

internal sealed class ColumnOrder {
    static readonly string[] Priority=("Time UpdateMillisec Exchange Contract Open High Low Close TotalVolume TotalTurnover OpenInterest PreOpenInterest "+
        "BidPrice1 BidPrice2 BidPrice3 BidPrice4 BidPrice5 BidVolume1 BidVolume2 BidVolume3 BidVolume4 BidVolume5 "+
        "AskPrice1 AskPrice2 AskPrice3 AskPrice4 AskPrice5 AskVolume1 AskVolume2 AskVolume3 AskVolume4 AskVolume5").Split(' ');
    readonly DataGrid grid;
    readonly Dictionary<DataGridColumn,string> keys=new Dictionary<DataGridColumn,string>();
    string file;
    public ColumnOrder(DataGrid grid){
        this.grid=grid;
        grid.ColumnReordered+=delegate {Save();};
    }
    public void Load(bool restoreVisibility){
        keys.Clear();
        var counts=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        foreach(var column in grid.Columns){
            var name=((TextBlock)column.Header).Text;
            if(name.StartsWith("root.",StringComparison.Ordinal))name=name.Substring(name.LastIndexOf('.')+1);
            int count; counts.TryGetValue(name,out count);counts[name]=count+1;
            keys[column]=name.ToUpperInvariant()+"\0"+count;
        }
        var serializer=new JavaScriptSerializer();
        string signature=serializer.Serialize(keys.Values.OrderBy(x=>x,StringComparer.Ordinal).ToArray());
        using(var sha=SHA256.Create()){
            string hash=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(signature))).Replace("-","");
            file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"IoTDBViewer","column-order",hash+".json");
        }
        string[] order=null;
        if(File.Exists(file)){
            try{order=serializer.Deserialize<string[]>(File.ReadAllText(file));}
            catch(Exception ex){MessageBox.Show("无法读取列顺序："+ex.Message);}
        }
        Apply(order??DefaultKeys());
        if(restoreVisibility && File.Exists(file+".visible")){
            try{
                var visible=new HashSet<string>(serializer.Deserialize<string[]>(File.ReadAllText(file+".visible")));
                foreach(var col in grid.Columns)col.Visibility=visible.Contains(keys[col])?Visibility.Visible:Visibility.Collapsed;
            }catch(Exception ex){MessageBox.Show("无法读取字段显示设置："+ex.Message);}
        }
    }
    string[] DefaultKeys(){
        return grid.Columns.OrderBy(c=>{
            string name=keys[c].Split('\0')[0];
            int rank=Array.FindIndex(Priority,p=>String.Equals(p,name,StringComparison.OrdinalIgnoreCase));
            return rank<0?int.MaxValue:rank;
        }).Select(c=>keys[c]).ToArray();
    }
    void Apply(string[] order){
        var columns=grid.Columns.ToDictionary(c=>keys[c],StringComparer.Ordinal);
        int index=0;
        foreach(var key in order.Concat(DefaultKeys()).Distinct()){
            DataGridColumn col;
            if(key!=null && columns.TryGetValue(key,out col))col.DisplayIndex=index++;
        }
    }
    void Save(){
        if(file==null || keys.Count!=grid.Columns.Count)return;
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var values=grid.Columns.OrderBy(c=>c.DisplayIndex).Select(c=>keys[c]).ToArray();
            File.WriteAllText(temp,new JavaScriptSerializer().Serialize(values));
            if(File.Exists(file))File.Replace(temp,file,null);else File.Move(temp,file);
        }catch(Exception ex){MessageBox.Show("无法保存列顺序："+ex.Message);}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    public void Reset(){
        try{if(File.Exists(file))File.Delete(file);Apply(DefaultKeys());}
        catch(Exception ex){MessageBox.Show("无法恢复列顺序："+ex.Message);}
    }
    public List<FieldChoice> Snapshot(){
        return grid.Columns.OrderBy(c=>c.DisplayIndex).Select(c=>new FieldChoice{
            Key=keys[c],Label=((TextBlock)c.Header).Text,Visible=c.Visibility==Visibility.Visible
        }).ToList();
    }
    public void UseTemplate(List<FieldChoice> fields,Action<DataGridColumn,bool> toggle){
        var visible=new HashSet<string>(fields.Where(f=>f.Visible).Select(f=>f.Key));
        if(!fields.Any(f=>keys.ContainsValue(f.Key))){throw new InvalidOperationException("当前表与模板没有同名字段。");}
        Apply(fields.Select(f=>f.Key).ToArray());
        foreach(var col in grid.Columns)toggle(col,visible.Contains(keys[col]));
        Save();
        string path=file+".visible", temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllText(temp,new JavaScriptSerializer().Serialize(visible.ToArray()));
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
