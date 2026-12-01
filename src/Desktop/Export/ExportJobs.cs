using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

internal static class ExportJobs {
    static readonly List<StackPanel> jobs=new List<StackPanel>();
    static readonly HashSet<string> active=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    static readonly SemaphoreSlim slots=new SemaphoreSlim(2);
    static Window monitor;
    static StackPanel list;
    public static bool Running {get{return active.Count>0;}}
    public static void Show(){
        if(monitor!=null){monitor.Show();monitor.Activate();return;}
        monitor=new Window{Icon=AppBrand.Mark,Title="导出任务",Width=650,Height=380,WindowStartupLocation=WindowStartupLocation.CenterScreen};
        list=new StackPanel{Margin=new Thickness(14)};
        foreach(var j in jobs)list.Children.Add(j);
        monitor.Content=new ScrollViewer{Content=list,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        monitor.Closed+=delegate {list.Children.Clear();monitor=null;list=null;};
        monitor.Show();
    }
    public static Dictionary<string,object> Credentials(Profile p){
        return new Dictionary<string,object>{{"host",p.Host},{"port",p.Port},{"user",p.User},{"model",p.Model},
            {"password",String.IsNullOrEmpty(p.Secret)?"":Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(p.Secret),null,DataProtectionScope.CurrentUser))}};
    }
    static ProcessStartInfo StartInfo(string script){
        string home=AppDomain.CurrentDomain.BaseDirectory;
        string python=Path.Combine(home,@"runtime\python.exe");
        if(!File.Exists(python))python=Path.Combine(home,@".venv\Scripts\python.exe");
        return new ProcessStartInfo(python,"-I -B \""+Path.Combine(home,"workers",script)+"\""){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8};
    }
    static JavaScriptSerializer Json(){return new JavaScriptSerializer{MaxJsonLength=int.MaxValue};}
    static void Send(Process p,Dictionary<string,object> req){
        byte[] data=Encoding.UTF8.GetBytes(Json().Serialize(req));p.StandardInput.BaseStream.Write(data,0,data.Length);p.StandardInput.Close();
    }
    public static async Task<string[]> Catalog(Profile profile,string op,string database,CancellationToken cancel=default(CancellationToken)){
        var reply=await ReadMetadata(profile,op,database,cancel).ConfigureAwait(false);
        return ((System.Collections.IEnumerable)reply["items"]).Cast<string>().ToArray();
    }
    public static Task<Dictionary<string,object>> ReadMetadata(Profile profile,string op,string database,CancellationToken cancel){
        return Task.Run(delegate{
            cancel.ThrowIfCancellationRequested();
            var req=Credentials(profile);req["op"]=op;req["database"]=database;
            using(var p=Process.Start(StartInfo("rpc_reader.py")))
            using(cancel.Register(delegate{try{if(!p.HasExited)p.Kill();}catch(InvalidOperationException){}})){
                var errors=p.StandardError.ReadToEndAsync();var output=p.StandardOutput.ReadToEndAsync();Send(p,req);
                if(!p.WaitForExit(op=="property_rows"?3600000:90000)){p.Kill();throw new TimeoutException("读取超时，请稍后重试。");}
                cancel.ThrowIfCancellationRequested();
                var reply=Json().Deserialize<Dictionary<string,object>>(output.Result);
                if(reply==null)throw new IOException(errors.Result);
                if(reply.ContainsKey("error"))throw new IOException((string)reply["error"]);
                return reply;
            }
        });
    }
    public static bool Choose(Window owner,string label,Dictionary<string,object> req){
        foreach(char ch in Path.GetInvalidFileNameChars())label=label.Replace(ch,'_');
        var save=new Microsoft.Win32.SaveFileDialog{FileName=label,AddExtension=true,OverwritePrompt=true,Filter="Excel 工作簿 (*.xlsx)|*.xlsx|CSV (*.csv)|*.csv|制表符文本 (*.txt)|*.txt|Parquet (*.parquet)|*.parquet",FilterIndex=2};
        if(save.ShowDialog(owner)!=true)return false;
        if(!active.Add(save.FileName)){MessageBox.Show(owner,"此文件已有导出任务，请选择其他文件名。");return false;}
        req["destination"]=save.FileName;Start(label,save.FileName,req);return true;
    }
    public static bool QueueBatch(Window owner,string label,string folder,Dictionary<string,object> req,string[] paths){
        if(paths.Length==0)throw new InvalidDataException("当前范围没有可导出的合约。");
        if(paths.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=paths.Length || paths.Any(active.Contains))throw new IOException("目标文件名重复或正在导出。");
        int existing=paths.Count(File.Exists);
        if(existing>0 && MessageBox.Show(owner,"覆盖已有的 "+existing+" 个同名文件？","行情导出",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return false;
        foreach(var path in paths)active.Add(path);
        Start(label,folder,req,paths);return true;
    }
    static string Duration(double seconds){
        var span=TimeSpan.FromSeconds(Math.Min(8640000,Math.Max(1,seconds)));
        return span.TotalHours>=1?((int)span.TotalHours)+"小时 "+span.Minutes+"分":span.Minutes>0?span.Minutes+"分 "+span.Seconds+"秒":span.Seconds+"秒";
    }
    static async void Start(string label,string path,Dictionary<string,object> req,string[] batchPaths=null){
        Show();
        var panel=new StackPanel{Margin=new Thickness(0,4,0,12)};
        panel.Children.Add(new TextBlock{Text=label,FontWeight=FontWeights.SemiBold});
        var bar=new ProgressBar{Height=7,Margin=new Thickness(0,5,0,5),Maximum=100};
        var status=new TextBlock{Text="排队中",TextWrapping=TextWrapping.Wrap};
        panel.Children.Add(bar);panel.Children.Add(status);panel.Children.Add(new TextBlock{Text=path,Foreground=Brushes.SlateGray,TextWrapping=TextWrapping.Wrap});
        jobs.Insert(0,panel);list.Children.Insert(0,panel);
        await slots.WaitAsync();
        try{
            var clock=Stopwatch.StartNew();status.Text="正在读取数据 · 正在估算剩余时间…";bar.IsIndeterminate=true;
            await Task.Run(delegate{
                using(var p=Process.Start(StartInfo("export_worker.py"))){
                    var errors=p.StandardError.ReadToEndAsync();
                    Send(p,req);req.Clear();
                    string line;bool finished=false;
                    while((line=p.StandardOutput.ReadLine())!=null){
                        var r=Json().Deserialize<Dictionary<string,object>>(line);
                        if(r.ContainsKey("error"))throw new IOException((string)r["error"]);
                        long n=Convert.ToInt64(r["rows"]);bool done=r.ContainsKey("done");
                        long? total=r["total"]==null?(long?)null:Convert.ToInt64(r["total"]);
                        panel.Dispatcher.Invoke(delegate{
                            double fraction=done?1:r.ContainsKey("fraction")?Convert.ToDouble(r["fraction"]):total>0?(double)n/total.Value:0;
                            bar.IsIndeterminate=!done && !total.HasValue && !r.ContainsKey("fraction");
                            bar.Value=done?100:Math.Min(99,fraction*100);
                            string eta=done?" · 用时 "+Duration(clock.Elapsed.TotalSeconds):fraction>0?" · 预计剩余 "+Duration(clock.Elapsed.TotalSeconds*(1-fraction)/fraction):total.HasValue || r.ContainsKey("fraction")?" · 正在估算剩余时间":" · 总量未知，已用时 "+Duration(clock.Elapsed.TotalSeconds);
                            string detail=r.ContainsKey("detail")?r["detail"]+" · ":"";
                            status.Text=detail+(done?"完成 · ":"已写入 ")+n.ToString("N0")+(done || !total.HasValue?"":" / "+total.Value.ToString("N0"))+" 行"+eta;
                        });
                        finished=done;
                    }
                    p.WaitForExit();
                    if(!finished || p.ExitCode!=0)throw new IOException("导出组件未完成写入。"+errors.Result);
                }
            });
        }catch(Exception ex){bar.IsIndeterminate=false;status.Text="失败 · "+ex.Message;}
        finally{req.Clear();foreach(var target in batchPaths??new[]{path})active.Remove(target);slots.Release();}
    }
}
