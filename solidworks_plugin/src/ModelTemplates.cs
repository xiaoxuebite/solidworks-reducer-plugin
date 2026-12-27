using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using SolidWorks.Interop.sldworks;

namespace ReducerSW {
    public static partial class Generator {
        sealed class NativeTemplateFile {
            public string name {get;set;}
            public string hash {get;set;}
        }

        sealed class NativeTemplate<T> {
            public NativeTemplateFile[] files {get;set;}
            public T data {get;set;}
        }

        sealed class ModelTemplates {
            readonly SldWorks app;
            readonly string output,root;
            readonly List<string> log;
            readonly JavaScriptSerializer json=new JavaScriptSerializer{MaxJsonLength=Int32.MaxValue};
            readonly bool enabled=System.Environment.GetEnvironmentVariable("REDUCER_DISABLE_TEMPLATES")!="1";

            public ModelTemplates(SldWorks app,string output,List<string> log) {
                this.app=app;this.output=output;this.log=log;
                root=Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
                    "ReducerSW","native-templates-v1",typeof(Generator).Assembly.GetName().Version.ToString(),app.RevisionNumber(),PluginLanguage.English?"en":"zh");
            }

            static string Hex(byte[] bytes) {
                return BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();
            }

            static string HashFile(string path) {
                using(var hash=SHA256.Create())
                using(var stream=File.OpenRead(path))return Hex(hash.ComputeHash(stream));
            }

            string Slot(string group,object parameters) {
                using(var hash=SHA256.Create())return Path.Combine(root,group,
                    Hex(hash.ComputeHash(Encoding.UTF8.GetBytes(json.Serialize(parameters)))));
            }

            void Note(string group,string message) {
                string line="Template ["+group+"]: "+message;
                log.Add(line);Console.WriteLine(line);
            }

            NativeTemplate<T> Load<T>(string slot) where T:class {
                string manifest=Path.Combine(slot,"template.json");
                if(!File.Exists(manifest))return null;
                var entry=json.Deserialize<NativeTemplate<T>>(File.ReadAllText(manifest));
                if(entry==null||entry.data==null||entry.files==null||entry.files.Length==0)
                    throw new InvalidDataException("missing template metadata");
                var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var file in entry.files) {
                    if(file==null||String.IsNullOrWhiteSpace(file.name)||file.name!=Path.GetFileName(file.name)||!names.Add(file.name))
                        throw new InvalidDataException("invalid cached filename");
                    if(!String.Equals(HashFile(Path.Combine(slot,file.name)),file.hash,StringComparison.Ordinal))
                        throw new InvalidDataException("cached file integrity check failed: "+file.name);
                }
                return entry;
            }

            void Publish<T>(string slot,IEnumerable<string> files,T data) {
                if(Directory.Exists(slot))return;
                string staging=Path.Combine(Path.GetDirectoryName(slot),"tmp-"+Guid.NewGuid().ToString("N"));
                try {
                    Directory.CreateDirectory(staging);
                    var entries=files.Select(source=>{
                        string name=Path.GetFileName(source);
                        string copy=Path.Combine(staging,name);
                        File.Copy(source,copy);
                        return new NativeTemplateFile{name=name,hash=HashFile(copy)};
                    }).ToArray();
                    File.WriteAllText(Path.Combine(staging,"template.json"),json.Serialize(new NativeTemplate<T>{files=entries,data=data}));
                    Directory.Move(staging,slot);
                } finally {
                    if(Directory.Exists(staging)) {
                        foreach(string file in Directory.GetFiles(staging))File.Delete(file);
                        Directory.Delete(staging);
                    }
                }
            }

            public List<string> Parts(string group,object parameters,List<object> metrics,Func<List<string>> build,params string[] reports) {
                if(!enabled)return build();
                GenerationControl.Checkpoint(PluginLanguage.Text("正在查找零件模板","Looking for part templates"));
                var timer=Stopwatch.StartNew();
                string slot=Slot(group,parameters);
                var copied=new List<string>();
                try {
                    var cached=Load<List<object>>(slot);
                    if(cached!=null) {
                        foreach(var file in cached.files) {
                            string destination=Path.Combine(output,file.name);
                            if(File.Exists(destination))throw new IOException("output already exists: "+file.name);
                            copied.Add(destination);
                            File.Copy(Path.Combine(slot,file.name),destination);
                        }
                        metrics.AddRange(cached.data);
                        Note(group,"reused in "+timer.ElapsedMilliseconds+" ms");
                        return copied.Where(path=>Path.GetExtension(path).Equals(".SLDPRT",StringComparison.OrdinalIgnoreCase)).ToList();
                    }
                } catch(Exception error) {
                    foreach(string path in copied)File.Delete(path);
                    Note(group,"fallback: "+error.Message);
                }
                int start=metrics.Count;
                var paths=build();
                Note(group,"generated in "+timer.ElapsedMilliseconds+" ms");
                if(paths.Count>0) {
                    try { Publish(slot,paths.Concat(reports.Select(name=>Path.Combine(output,name))),metrics.Skip(start).ToList()); }
                    catch(Exception error) { Note(group,"could not save template: "+error.Message); }
                }
                return paths;
            }

            string[] Dependencies(string assembly) {
                var values=app.GetDocumentDependencies2(assembly,false,false,false) as Array;
                if(values==null||values.Length==0||values.Length%2!=0)
                    throw new InvalidDataException("could not read assembly references");
                return values.Cast<string>().Where((value,index)=>index%2==1).Select(Path.GetFullPath).ToArray();
            }

            public T Assembly<T>(string group,object parameters,List<string> parts,Func<T> build) where T:class {
                if(!enabled)return build();
                GenerationControl.BeginAssembly();
                string target=ModelPresentation.OutputPath(output,"reducer_assembly.SLDASM");
                var timer=Stopwatch.StartNew();
                string slot=null;
                bool copied=false;
                try {
                    var references=parts.ToDictionary(Path.GetFileName,Path.GetFullPath,StringComparer.OrdinalIgnoreCase);
                    slot=Slot(group,new {parameters,parts=references.OrderBy(pair=>pair.Key,StringComparer.OrdinalIgnoreCase).
                        Select(pair=>new {name=pair.Key,hash=HashFile(pair.Value)}).ToArray()});
                    var cached=Load<T>(slot);
                    if(cached!=null) {
                        string source=ModelPresentation.OutputPath(slot,"reducer_assembly.SLDASM");
                        var old=Dependencies(source);
                        var expected=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach(string dependency in old) {
                            string replacement;
                            if(!references.TryGetValue(Path.GetFileName(dependency),out replacement)||!expected.Add(replacement))
                                throw new InvalidDataException("unexpected cached assembly reference: "+dependency);
                        }
                        if(File.Exists(target))throw new IOException("assembly output already exists");
                        copied=true;
                        File.Copy(source,target);
                        foreach(string dependency in old)
                            if(!app.ReplaceReferencedDocument(target,dependency,references[Path.GetFileName(dependency)]))
                                throw new InvalidDataException("could not update assembly reference: "+dependency);
                        var actual=Dependencies(target);
                        if(!expected.SetEquals(actual))
                            throw new InvalidDataException("copied assembly has unexpected references: "+String.Join(", ",actual.Where(path=>!expected.Contains(path)).Take(3)));
                        Note(group,"reused in "+timer.ElapsedMilliseconds+" ms");
                        return cached.data;
                    }
                } catch(Exception error) {
                    if(copied)File.Delete(target);
                    Note(group,"fallback: "+error.Message);
                }
                var result=build();
                Note(group,"generated in "+timer.ElapsedMilliseconds+" ms");
                if(slot!=null) {
                    try { Publish(slot,new[]{target},result); }
                    catch(Exception error) { Note(group,"could not save template: "+error.Message); }
                }
                return result;
            }
        }
    }
}
