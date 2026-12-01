using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

internal sealed class FieldChoice {
    public string Key {get;set;}
    public string Label {get;set;}
    public bool Visible {get;set;}
    public FieldChoice Copy(){return (FieldChoice)MemberwiseClone();}
}
internal sealed class FieldTemplate {
    public string Id {get;set;}
    public string Name {get;set;}
    public List<FieldChoice> Fields {get;set;}
    public override string ToString(){return Name;}
}
internal sealed class TemplateStore {
    readonly string folder;
    readonly JavaScriptSerializer json=new JavaScriptSerializer();
    public TemplateStore(string home){
        folder=Path.Combine(home,"field-templates");Directory.CreateDirectory(folder);
        string legacy=Path.Combine(home,"column-order");
        string marker=Path.Combine(folder,"legacy-imported");
        if(!File.Exists(marker)){
            if(Directory.Exists(legacy))foreach(string path in Directory.GetFiles(legacy,"*.json")){
                string hash=Path.GetFileNameWithoutExtension(path);
                Guid id;
                if(hash.Length!=64 || !Guid.TryParseExact(hash.Substring(0,32),"N",out id))continue;
                if(File.Exists(FileFor(id.ToString("N"))))continue;
                var order=json.Deserialize<string[]>(File.ReadAllText(path));
                Save(new FieldTemplate{Id=id.ToString("N"),Name="原有列顺序 · "+hash.Substring(0,8),Fields=order.Select(k=>new FieldChoice{Key=k,Label=k.Split('\0')[0],Visible=true}).ToList()});
            }
            File.WriteAllText(marker,"1");
        }
    }
    string FileFor(string id){return Path.Combine(folder,Guid.ParseExact(id,"N").ToString("N")+".json");}
    public List<FieldTemplate> All(){
        return Directory.GetFiles(folder,"*.json").Select(path=>{
            var t=json.Deserialize<FieldTemplate>(File.ReadAllText(path));
            if(t==null || !String.Equals(FileFor(t.Id),path,StringComparison.OrdinalIgnoreCase) || t.Fields==null)
                throw new InvalidDataException("模板文件无效："+path);
            return t;
        }).OrderBy(t=>t.Name).ToList();
    }
    public void Save(FieldTemplate template){
        string path=FileFor(template.Id),temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllText(temp,json.Serialize(template));
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    public void Delete(string id){File.Delete(FileFor(id));}
}
