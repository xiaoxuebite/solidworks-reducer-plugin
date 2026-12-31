using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using SolidWorks.Interop.sldworks;

namespace ReducerSW {
    // User-owned reference designs have their own sketch constraints and assembly mates.
    // Do not apply the generated model's station plan to those native features.
    public sealed class NativeTwoStage {
        public sealed class Part {
            public string file {get;set;}
            public int bodies {get;set;}
            public int instances {get;set;}
            public object[][] sequence {get;set;}
            public string[] features {get;set;}
            public Dictionary<string,double> dimensions {get;set;}
            public override string ToString() {return Path.GetFileNameWithoutExtension(file);}
        }
        public sealed class Catalog {
            public string assembly {get;set;}
            public int components {get;set;}
            public Part[] parts {get;set;}
        }
        public sealed class Edit {
            public string file {get;set;}
            public string dimension {get;set;}
            public double mm {get;set;}
        }
        static readonly string Library=Path.Combine(Generator.ProjectRoot(),"native_templates","two_stage");
        static string Index {get{return Path.Combine(Library,"tree.json");}}
        public static bool Available {get{return File.Exists(Index);}}
        static string CheckedName(string name,string extension) {
            if(String.IsNullOrWhiteSpace(name)||Path.GetFileName(name)!=name||!name.EndsWith(extension,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unexpected template filename: "+name);
            return name;
        }
        public static Catalog Read() {
            var catalog=new JavaScriptSerializer().Deserialize<Catalog>(File.ReadAllText(Index));
            CheckedName(catalog.assembly,".SLDASM");
            if(catalog.parts.Length!=45||catalog.components!=123)throw new InvalidDataException("Incomplete two-stage template index");
            foreach(var p in catalog.parts) {
                CheckedName(p.file,".SLDPRT");
                if(p.sequence==null||p.instances<1)throw new InvalidDataException("Incomplete feature index: "+p.file);
            }
            return catalog;
        }
        static string[] References(SldWorks sw,string file) {
            var list=sw.GetDocumentDependencies2(file,false,false,false) as Array;
            if(list==null||list.Length%2!=0)throw new IOException("Cannot read native assembly references");
            return list.Cast<string>().Where((v,i)=>i%2==1).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        static ModelDoc2 Open(SldWorks sw,string file,int kind) {
            int errors=0,warnings=0;
            var doc=(ModelDoc2)sw.OpenDoc6(file,kind,1,"",ref errors,ref warnings);
            if(doc==null||errors!=0||!String.Equals(doc.GetPathName(),file,StringComparison.OrdinalIgnoreCase))
                throw new IOException("OpenDoc6 "+errors+" / "+warnings+" "+file);
            return doc;
        }
        static void Save(ModelDoc2 doc) {
            int errors=0,warnings=0;
            if(!doc.Save3(1,ref errors,ref warnings)||errors!=0)throw new IOException(doc.GetTitle()+" Save3 "+errors);
        }
        static void CheckValue(ModelDoc2 doc,Edit e,double mm) {
            var dim=doc.Parameter(e.dimension) as Dimension;
            if(dim==null||Math.Abs(dim.SystemValue*1000-mm)>.0001)
                throw new InvalidDataException(e.file+" / "+e.dimension+" "+PluginLanguage.Text("尺寸与预期不符","dimension mismatch"));
        }
        static void Modify(SldWorks sw,string file,Part part,Edit[] edits) {
            var doc=Open(sw,file,1);
            try {
                foreach(var e in edits) {
                    CheckValue(doc,e,part.dimensions[e.dimension]);
                    var dim=(Dimension)doc.Parameter(e.dimension);
                    if(dim.ReadOnly||dim.SetSystemValue3(e.mm/1000,1,null)!=0)
                        throw new InvalidOperationException(e.file+" / "+e.dimension+" "+PluginLanguage.Text("无法驱动此尺寸","dimension cannot be driven"));
                }
                if(!doc.ForceRebuild3(false))throw new InvalidOperationException(part.file+" "+PluginLanguage.Text("重建失败","rebuild failed"));
                foreach(var e in edits)CheckValue(doc,e,e.mm);
                VerifyPart(doc,part);
                Save(doc);
            } finally {sw.CloseDoc(doc.GetTitle());}
        }
        static void VerifyPart(ModelDoc2 doc,Part part) {
            var bodies=((PartDoc)doc).GetBodies2(0,false) as object[];
            if(bodies==null||bodies.Length!=part.bodies)throw new InvalidDataException(part.file+" body count");
            var audit=NativeAudit.InspectFeatures(doc);
            if(audit.issues.Count>0)throw new InvalidDataException(part.file+" / "+String.Join(", ",audit.issues.Take(5)));
            var actual=audit.features.SkipWhile(f=>f.type!="OriginProfileFeature").Skip(1).ToArray();
            if(actual.Length!=part.sequence.Length)
                throw new InvalidDataException(part.file+" feature count: "+actual.Length+" / "+part.sequence.Length);
            for(int i=0;i<actual.Length;i++) {
                var f=actual[i];var row=part.sequence[i];
                if(f.depth!=(int)row[0]||f.type!=(string)row[1]||f.name!=(string)row[2])
                    throw new InvalidDataException(part.file+" / "+f.name+" ("+f.type+") / "+row[2]+" ("+row[1]+")");
            }
        }
        public static string Generate(SldWorks sw,string root,Edit[] edits) {
            var catalog=Read();
            var parts=catalog.parts.ToDictionary(p=>p.file,StringComparer.OrdinalIgnoreCase);
            var json=new JavaScriptSerializer();
            foreach(var e in edits) {
                if(!parts.ContainsKey(e.file)||!parts[e.file].dimensions.ContainsKey(e.dimension)||e.mm<=0||Double.IsNaN(e.mm)||Double.IsInfinity(e.mm))
                    throw new ArgumentException(e.file+" / "+e.dimension);
            }
            string token=Guid.NewGuid().ToString("N").Substring(0,6);
            string folder=Path.Combine(Path.GetFullPath(root),DateTime.Now.ToString("yyyyMMdd_HHmmss")+"_tree_"+token);
            string prefix=(PluginLanguage.English?"Ref":"原型")+token+"_";
            string assembly=Path.Combine(folder,prefix+catalog.assembly);
            Directory.CreateDirectory(folder);
            var files=parts.Keys.ToDictionary(k=>k,k=>Path.Combine(folder,prefix+k),StringComparer.OrdinalIgnoreCase);
            bool saved=sw.CommandInProgress;
            try {
                sw.CommandInProgress=true;
                File.Copy(Path.Combine(Library,catalog.assembly),assembly);
                foreach(var pair in files)File.Copy(Path.Combine(Library,pair.Key),pair.Value);
                var deps=References(sw,assembly);
                if(deps.Length!=parts.Count)throw new InvalidDataException("Assembly references: "+deps.Length);
                foreach(string dep in deps) {
                    string replacement=files[Path.GetFileName(dep)];
                    if(!sw.ReplaceReferencedDocument(assembly,dep,replacement))throw new IOException("Reference: "+dep);
                }
                if(!new HashSet<string>(files.Values,StringComparer.OrdinalIgnoreCase).SetEquals(References(sw,assembly)))
                    throw new IOException("Assembly references were not isolated");
                foreach(var group in edits.GroupBy(e=>e.file,StringComparer.OrdinalIgnoreCase))
                    Modify(sw,files[group.Key],parts[group.Key],group.ToArray());
                var doc=Open(sw,assembly,2);
                try {
                    var components=(object[])((AssemblyDoc)doc).GetComponents(false);
                    if(components.Length!=catalog.components)throw new InvalidDataException("Unexpected component count "+components.Length);
                    var expected=files.ToDictionary(p=>p.Value,p=>parts[p.Key],StringComparer.OrdinalIgnoreCase);
                    var counts=components.Cast<Component2>().GroupBy(c=>c.GetPathName(),StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g=>g.Key,g=>g.Count(),StringComparer.OrdinalIgnoreCase);
                    var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach(Component2 c in components) {
                        string path=c.GetPathName();var model=c.GetModelDoc2() as ModelDoc2;
                        if(!expected.ContainsKey(path)||c.IsSuppressed()||model==null||
                            !String.Equals(path,model.GetPathName(),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException(c.Name2+" "+path);
                        if(!seen.Add(path))continue;
                        var part=expected[path];
                        if(counts[path]!=part.instances)throw new InvalidDataException(part.file+" instance count: "+counts[path]);
                        VerifyPart(model,part);
                        foreach(var e in edits.Where(e=>e.file.Equals(part.file,StringComparison.OrdinalIgnoreCase)))CheckValue(model,e,e.mm);
                    }
                    if(seen.Count!=parts.Count)throw new InvalidDataException("Incomplete component set");
                    if(edits.Length>0) {
                        if(!doc.ForceRebuild3(false))throw new InvalidDataException(PluginLanguage.Text("参考总装重建失败","Reference assembly rebuild failed"));
                        var audit=NativeAudit.InspectFeatures(doc);
                        if(audit.issues.Count>0)throw new InvalidDataException(String.Join(", ",audit.issues.Take(5)));
                        Save(doc);
                    }
                    doc.ViewZoomtofit2();
                    File.WriteAllText(Path.Combine(folder,"native_tree_report.json"),json.Serialize(new{
                        assembly=Path.GetFileName(assembly),components=components.Length,edits,
                        parts=catalog.parts.Select(p=>new{source=p.file,file=Path.GetFileName(files[p.file]),p.bodies,p.instances,p.features,verified_features=p.sequence.Length})}));
                    return assembly;
                } finally {sw.CloseDoc(doc.GetTitle());}
            } catch(Exception ex) {
                File.WriteAllText(Path.Combine(folder,"incomplete.txt"),ex.Message);throw;
            } finally {sw.CommandInProgress=saved;}
        }
    }
}
