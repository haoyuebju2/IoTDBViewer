using System;
using System.Collections.Generic;
using System.Linq;

internal sealed class DeviceNode {
    readonly SortedDictionary<string,DeviceNode> children=new SortedDictionary<string,DeviceNode>(StringComparer.Ordinal);
    public IEnumerable<DeviceNode> Children {get{return children.Values;}}
    public string Name {get;private set;}
    public string Path {get;private set;}
    public bool IsDevice {get;private set;}

    DeviceNode(string name,string path){Name=name;Path=path;}

    // A quoted IoTDB node may contain dots and doubled backticks.
    static IEnumerable<string> Segments(string path){
        int start=0;
        bool quoted=false;
        for(int i=0;i<path.Length;i++){
            if(path[i]=='`'){
                if(quoted && i+1<path.Length && path[i+1]=='`'){i++;continue;}
                quoted=!quoted;
            }else if(path[i]=='.' && !quoted){
                yield return path.Substring(start,i-start);start=i+1;
            }
        }
        yield return path.Substring(start);
    }

    public static IEnumerable<DeviceNode> Build(string database,IEnumerable<string> paths,bool tree){
        var root=new DeviceNode("",database);
        foreach(string path in paths){
            bool relative=tree && path.StartsWith(database+".",StringComparison.Ordinal);
            var names=relative?Segments(path.Substring(database.Length+1)):new[]{path};
            var node=root;
            foreach(string name in names){
                DeviceNode child;
                if(!node.children.TryGetValue(name,out child)){
                    child=new DeviceNode(name,relative?node.Path+"."+name:path);
                    node.children.Add(name,child);
                }
                node=child;
            }
            node.IsDevice=true;
        }
        return root.Children;
    }
}
