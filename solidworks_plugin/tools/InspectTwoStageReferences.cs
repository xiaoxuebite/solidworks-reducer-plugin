using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using SolidWorks.Interop.sldworks;

// Read-only source inspection. Does not rebuild, save, transform or select a source model.
// Usage: InspectTwoStageReferences.exe assembly.sldasm output.json [core-only]
class InspectTwoStageReferences {
    static string Hash(string path){using(var hash=SHA256.Create())using(var source=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))return BitConverter.ToString(hash.ComputeHash(source)).Replace("-","").ToLowerInvariant();}
    static IntPtr Id(object item){IntPtr id=Marshal.GetIUnknownForObject(item);Marshal.Release(id);return id;}
    static double[] Mm(double[] a){return a==null?null:a.Select(v=>v*1000).ToArray();}
    static double[] BoxUnion(IEnumerable<double[]> boxes){var result=new[]{Double.PositiveInfinity,Double.PositiveInfinity,Double.PositiveInfinity,Double.NegativeInfinity,Double.NegativeInfinity,Double.NegativeInfinity};bool found=false;foreach(var b in boxes){if(b==null)continue;found=true;for(int i=0;i<3;i++){result[i]=Math.Min(result[i],b[i]);result[i+3]=Math.Max(result[i+3],b[i+3]);}}return found?result:null;}
    static object Property(ModelDoc2 doc){var result=new Dictionary<string,object>();try{var manager=doc.Extension.get_CustomPropertyManager("");foreach(string name in manager.GetNames() as object[]??new object[0]){string raw,resolved;manager.Get2(name,out raw,out resolved);result[name]=new{raw,resolved};}}catch(Exception e){result["inspection_error"]=e.Message;}return result;}
    static void FeatureData(Feature f,int depth,HashSet<IntPtr> visited,List<object> features,List<object> dimensions){
        if(f==null||depth>12||!visited.Add(Id(f)))return;
        string type=f.GetTypeName2();object pattern=null;
        if(type=="CirPattern")try{var d=(CircularPatternFeatureData)f.GetDefinition();pattern=new{count=d.TotalInstances,spacing_rad=d.Spacing,equal_spacing=d.EqualSpacing,body_pattern=d.BodyPattern};}catch(Exception e){pattern=new{error=e.Message};}
        bool warning;int error=f.GetErrorCode2(out warning);features.Add(new{name=f.Name,type,depth,error,warning,pattern});
        try{var display=(DisplayDimension)f.GetFirstDisplayDimension();var seen=new HashSet<IntPtr>();while(display!=null&&seen.Add(Id(display))){var d=(Dimension)display.GetDimension2(0);if(d!=null)dimensions.Add(new{feature=f.Name,name=d.FullName,value_si=d.SystemValue,dimension_type=d.GetType()});display=(DisplayDimension)f.GetNextDisplayDimension(display);}}catch{}
        var child=(Feature)f.GetFirstSubFeature();var siblings=new HashSet<IntPtr>();while(child!=null&&siblings.Add(Id(child))){FeatureData(child,depth+1,visited,features,dimensions);child=(Feature)child.GetNextSubFeature();}
    }
    static object Part(ModelDoc2 doc,string path){
        var part=(PartDoc)doc;var bodies=part.GetBodies2(0,false) as object[]??new object[0];var bodyInfo=new List<object>();var cylinders=new List<object>();var toruses=new List<object>();var spheres=new List<object>();
        foreach(Body2 body in bodies){var faces=body.GetFaces() as object[]??new object[0];bodyInfo.Add(new{name=body.Name,box_mm=Mm((double[])body.GetBodyBox()),face_count=faces.Length});foreach(Face2 face in faces){var surface=(Surface)face.GetSurface();if(surface.IsCylinder()){var p=(double[])surface.CylinderParams;cylinders.Add(new{body=body.Name,origin_mm=Mm(p.Take(3).ToArray()),axis=p.Skip(3).Take(3).ToArray(),radius_mm=p[6]*1000,box_mm=Mm((double[])face.GetBox()),area_mm2=face.GetArea()*1e6});}if(surface.IsTorus()){var p=(double[])surface.TorusParams;toruses.Add(new{body=body.Name,center_mm=Mm(p.Take(3).ToArray()),axis=p.Skip(3).Take(3).ToArray(),major_mm=p[6]*1000,minor_mm=p[7]*1000});}if(surface.IsSphere()){var p=(double[])surface.SphereParams;spheres.Add(new{body=body.Name,center_mm=Mm(p.Take(3).ToArray()),radius_mm=p[3]*1000});}}}
        var features=new List<object>();var dimensions=new List<object>();var visited=new HashSet<IntPtr>();for(var f=(Feature)doc.FirstFeature();f!=null;f=(Feature)f.GetNextFeature())FeatureData(f,0,visited,features,dimensions);
        return new{file=path,title=doc.GetTitle(),saved_read_only=doc.IsOpenedReadOnly(),save_flag=doc.GetSaveFlag(),source_sha256=Hash(path),body_count=bodies.Length,box_mm=BoxUnion(bodies.Cast<Body2>().Select(b=>Mm((double[])b.GetBodyBox()))),bodies=bodyInfo,cylinders,toruses,spheres,features,dimensions,custom_properties=Property(doc)};
    }
    static bool Core(string file){string n=Path.GetFileNameWithoutExtension(file);return n.Contains("齿轮")||n=="中间轴"||n=="输出轴"||n=="箱盖"||n=="箱座"||n.Contains("轴承GB")||n=="高速轴1"||n=="中速轴2"||n=="低速轴3"||n=="上箱体"||n=="下箱体";}
    [STAThread]static int Main(string[] args){
        var opened=new List<ModelDoc2>();SldWorks app=null;var initial=new HashSet<IntPtr>();var hashes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        try{
            if(args.Length<2)throw new Exception("assembly.sldasm and output.json are required.");app=(SldWorks)Marshal.GetActiveObject("SldWorks.Application");foreach(object item in app.GetDocuments() as object[]??new object[0])initial.Add(Id(item));
            string assemblyPath=Path.GetFullPath(args[0]);hashes[assemblyPath]=Hash(assemblyPath);int error=0,warning=0;var doc=(ModelDoc2)app.GetOpenDocumentByName(assemblyPath);if(doc==null){doc=(ModelDoc2)app.OpenDoc6(assemblyPath,2,3,"",ref error,ref warning);if(doc!=null)opened.Add(doc);}if(doc==null||error!=0)throw new Exception("Assembly read-only open failed: "+error+" warning="+warning);if(!String.Equals(doc.GetPathName(),assemblyPath,StringComparison.OrdinalIgnoreCase))throw new Exception("SW returned another same-named assembly.");
            var assembly=(AssemblyDoc)doc;assembly.ResolveAllLightWeightComponents(false);var components=assembly.GetComponents(false) as object[]??new object[0];var componentInfo=new List<object>();var partInfo=new List<object>();var seenPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(Component2 component in components){string path=component.GetPathName();var model=component.GetModelDoc2() as ModelDoc2;componentInfo.Add(new{name=component.Name2,file=path,configuration=component.ReferencedConfiguration,resolved=model!=null,suppression=component.GetSuppression(),is_fixed=component.IsFixed(),transform=component.Transform2==null?null:(double[])component.Transform2.ArrayData,box_mm=Mm(component.GetBox(false,false) as double[])});if(String.IsNullOrEmpty(path)||!File.Exists(path)||!seenPaths.Add(path))continue;hashes[path]=Hash(path);if(args.Length>2&&!Core(path))continue;if(model==null){int e=0,w=0;model=(ModelDoc2)app.OpenDoc6(path,1,3,"",ref e,ref w);if(model!=null)opened.Add(model);}
                if(model!=null&&model.GetType()==1){Console.WriteLine("Inspect "+Path.GetFileName(path));partInfo.Add(Part(model,path));}}
            var result=new{schema_version=1,source_assembly=assemblyPath,source_sha256=hashes[assemblyPath],revision=app.RevisionNumber(),assembly_open_error=error,assembly_open_warning=warning,component_count=components.Length,top_level_count=(assembly.GetComponents(true) as object[]??new object[0]).Length,components=componentInfo,parts=partInfo,source_hashes=hashes};
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[1])));File.WriteAllText(args[1],new JavaScriptSerializer{MaxJsonLength=Int32.MaxValue,RecursionLimit=128}.Serialize(result));foreach(var h in hashes)if(Hash(h.Key)!=h.Value)throw new Exception("Source file changed: "+h.Key);Console.WriteLine("Read-only inspection saved: "+args[1]);return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        finally{if(app!=null){foreach(object item in app.GetDocuments() as object[]??new object[0]){var d=item as ModelDoc2;if(d!=null&&!initial.Contains(Id(d)))app.CloseDoc(d.GetTitle());}}}
    }
}
