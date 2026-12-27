using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace ReducerSW {
    public static partial class Generator {
        static readonly string[] OneStageDrawingParts={
            "drive_gear_shaft","driven_shaft","driven_gear","housing","cover",
            "low_blank_cover","high_blank_cover","low_through_cover","high_through_cover",
            "oil_retaining_ring","vent_plug","oil_level_cover","oil_level_indicator"
        };

        public static string ExportOneStageDrawings(SldWorks app,string directory,string template=null) {
            return ExportReducerDrawings(app,directory,template);
        }

        static string ReferenceSheet(string id) {
            if(id=="reducer_assembly")return "gb_a1";
            if(id=="housing"||id=="cover")return "gb_a2";
            if(id=="driven_gear"||id=="high_wheel"||id=="low_wheel"||id=="low_pinion"||
                id.EndsWith("_through_cover")||id.EndsWith("_blank_cover")||
                id=="oil_retaining_ring"||id=="vent_plug")return "gb_a4p";
            return "gb_a4";
        }

        static IEnumerable<string> DrawingTemplateFolders(SldWorks app,string fallback) {
            var paths=new List<string>();
            if(!String.IsNullOrEmpty(fallback))paths.Add(Path.GetDirectoryName(fallback));
            string locations=app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swFileLocationsDocumentTemplates);
            foreach(string location in (locations??"").Split(';'))paths.Add(location.Trim());
            int revision;
            if(Int32.TryParse(app.RevisionNumber().Split('.')[0],out revision))
                paths.Add(Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData),
                    "SOLIDWORKS","SOLIDWORKS "+(1992+revision),"templates"));
            return paths.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        // Reserve space for dimensions, cutting lines, title and parts list before adding annotations.
        static readonly int[,] DrawingRatios={
            {50,1},{20,1},{10,1},{8,1},{5,1},{4,1},{3,1},{5,2},{2,1},{3,2},{1,1},
            {4,5},{2,3},{1,2},{2,5},{1,3},{1,4},{1,5},{1,8},{1,10},{1,20},{1,50},{1,100}
        };

        public static string ExportReducerDrawings(SldWorks app,string directory,string template=null) {
            string folder=Path.GetFullPath(directory);
            var parameters=new JavaScriptSerializer().Deserialize<Parameters>(
                File.ReadAllText(Path.Combine(folder,"parameters.json")));
            Validate(parameters);
            bool twoStage=parameters.schema_version==5;
            IEnumerable<string> partNames=twoStage?TwoStageDrawingParts(parameters.two_stage):OneStageDrawingParts;
            RegisterModelNames(parameters);
            var assembly=ModelPresentation.FindModel(folder,"reducer_assembly.SLDASM");
            if(assembly==null) {
                var candidates=Directory.GetFiles(folder,"reducer_assembly_remate_*.SLDASM").Concat(Directory.GetFiles(folder,"减速器重装_*.SLDASM")).ToArray();
                if(candidates.Length>1)throw new ArgumentException(PluginLanguage.Text("目录里有多个另存的总装。请保留一个明确的总装输入，或使用含 reducer_assembly.SLDASM 的生成目录。","Several reassembled models were found. Choose a folder with one assembly."));
                assembly=candidates.SingleOrDefault();
            }
            var ids=partNames.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var numbers=ids.Select((id,index)=>new{ id,number=(twoStage?"R2-":"R1-")+(index+1).ToString("00") })
                .ToDictionary(item=>item.id,item=>item.number,StringComparer.OrdinalIgnoreCase);
            numbers.Add("reducer_assembly",twoStage?"R2-00":"R1-00");
            var models=ids.Select(name=>ModelPresentation.FindModel(folder,name+".SLDPRT")).Where(path=>path!=null).ToList();
            if(assembly!=null)models.Add(assembly);
            if(models.Count==0)throw new ArgumentException(PluginLanguage.Text("目录中没有可出图的减速器零件或总装。","No reducer parts or assemblies were found for drawing generation."));
            bool automatic=String.IsNullOrEmpty(template);
            if(automatic)template=app.GetDocumentTemplate(3,"",0,0,0);
            var folders=automatic?DrawingTemplateFolders(app,template).ToArray():new string[0];
            string output=Path.Combine(ReducerAddin.DefaultOutputDirectory(folder),PluginLanguage.Text("工程图_","drawings_")+DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")+"_"+Guid.NewGuid().ToString("N").Substring(0,6));
            Directory.CreateDirectory(output);
            var quantities=ReadDrawingQuantities(app,assembly);
            int nextNumber=ids.Length+1;
            foreach(string id in quantities.Keys.Select(ModelPresentation.ModelId).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(id=>id,StringComparer.OrdinalIgnoreCase)) {
                if(!numbers.ContainsKey(id))numbers.Add(id,(twoStage?"R2-":"R1-")+(nextNumber++).ToString("00"));
            }
            var failures=new List<string>();
            var drawingWarnings=new List<string>();
            foreach(string model in models) {
                try {
                    string format=ReferenceSheet(model==assembly?"reducer_assembly":ModelPresentation.ModelId(model))+".drwdot";
                    string selected=automatic?folders.Select(dir=>Path.Combine(dir,format)).FirstOrDefault(File.Exists):template;
                    if(selected==null&&File.Exists(template)) {
                        selected=template;
                        string message=PluginLanguage.Text("未找到 "+format+"，使用默认模板。",format+" missing, using default template.");
                        if(!drawingWarnings.Contains(message))drawingWarnings.Add(message);
                    }
                    if(!File.Exists(selected))throw new FileNotFoundException(PluginLanguage.Text("缺少工程图模板 ","Missing drawing template ")+(automatic?format:template));
                    string warning=ExportModelDrawing(app,model,selected,output,parameters,numbers,quantities);
                    if(warning.Length>0)drawingWarnings.Add(warning);
                }
                catch(Exception error) { failures.Add(Path.GetFileName(model)+PluginLanguage.Text("：",": ")+PluginLanguage.ErrorText(error.Message)); }
            }
            string result=(twoStage?PluginLanguage.Text("二级减速器","Two-stage reducer"):PluginLanguage.Text("一级减速器","One-stage reducer"))+PluginLanguage.Text("已完成 "," completed ")+(models.Count-failures.Count)+"/"+models.Count+PluginLanguage.Text(" 张工程图。"," drawings.")+System.Environment.NewLine+output;
            if(failures.Count>0)result+=System.Environment.NewLine+String.Join(System.Environment.NewLine,failures);
            if(drawingWarnings.Count>0)result+=System.Environment.NewLine+String.Join(System.Environment.NewLine,drawingWarnings);
            return result;
        }

        static string ExportModelDrawing(SldWorks app,string model,string template,string output,Parameters parameters,
            IDictionary<string,string> numbers,IDictionary<string,int> quantities) {
            var existing=(ModelDoc2)app.GetOpenDocumentByName(model);
            var source=existing;
            ModelDoc2 doc=null;
            string sourceTitle=null;
            try {
                int errors=0,warnings=0;
                bool assembly=String.Equals(Path.GetExtension(model),".SLDASM",StringComparison.OrdinalIgnoreCase);
                if(source==null)
                    source=(ModelDoc2)app.OpenDoc6(model,assembly?2:1,
                        (int)(swOpenDocOptions_e.swOpenDocOptions_Silent|swOpenDocOptions_e.swOpenDocOptions_ReadOnly),
                        "",ref errors,ref warnings);
                if(source==null||errors!=0)throw new Exception(PluginLanguage.Text("打开模型失败，代码 ","Could not open model. Code ")+errors);
                sourceTitle=source.GetTitle();
                if(existing!=null&&existing.GetSaveFlag())throw new Exception(PluginLanguage.Text("模型在 SOLIDWORKS 中有未保存的改动，请先保存。","Save changes to the model in SOLIDWORKS before generating drawings."));

                doc=(ModelDoc2)app.NewDocument(template,0,0,0);
                if(doc==null)throw new Exception(PluginLanguage.Text("工程图模板未能打开。","Could not open the drawing template."));
                var drawing=(DrawingDoc)doc;
                var sheet=(Sheet)drawing.GetCurrentSheet();
                sheet.SetName(PluginLanguage.Text("图纸1","Sheet 1"));
                double width=0,height=0;
                sheet.GetSize(ref width,ref height);
                if(width<=0||height<=0)throw new Exception(PluginLanguage.Text("无法读取图纸尺寸。","Could not read the sheet size."));
                bool firstAngle=((double[])sheet.GetProperties2())[4]!=0;
                string stem=assembly?"reducer_assembly":ModelPresentation.ModelId(model);
                bool structural=assembly||stem=="housing"||stem=="cover";
                bool detailedHousing=stem=="housing"&&parameters.schema_version!=5&&parameters.housing!=null&&parameters.assembly_layout!=null;
                bool detailedCover=stem=="cover"&&parameters.schema_version!=5&&parameters.housing!=null&&parameters.assembly_layout!=null;
                bool detailedCasting=detailedCover||detailedHousing;
                bool shaft=stem.EndsWith("_shaft",StringComparison.OrdinalIgnoreCase);
                bool detailedPinion=stem=="drive_gear_shaft"&&parameters.gears!=null;
                bool detailedDrivenShaft=stem=="driven_shaft"&&parameters.schema_version!=5;
                bool detailedDrivenGear=stem=="driven_gear"&&parameters.schema_version!=5&&parameters.gears!=null;
                var indicator=stem=="oil_level_indicator"?(parameters.auxiliary??new AuxiliarySpec[0])
                    .FirstOrDefault(part=>part.name==stem&&part.kind=="indicator"):null;
                var oilCover=stem=="oil_level_cover"?(parameters.auxiliary??new AuxiliarySpec[0])
                    .FirstOrDefault(part=>part.name==stem&&part.kind=="oil_cover"):null;
                var vent=stem=="vent_plug"?(parameters.auxiliary??new AuxiliarySpec[0])
                    .FirstOrDefault(part=>part.name==stem&&part.kind=="vent"):null;
                var throughCover=(parameters.through_covers??new ThroughCover[0]).FirstOrDefault(part=>part.name==stem);
                var blankCover=stem=="high_blank_cover"?parameters.high_blank_cover:stem=="low_blank_cover"?parameters.blank_cover:null;
                bool oilRing=stem=="oil_retaining_ring";
                bool singleAxialSection=throughCover!=null||blankCover!=null||oilRing;
                bool lowSpeedCover=stem=="low_blank_cover"||stem=="low_through_cover";
                bool gear=stem=="driven_gear"||stem=="high_wheel"||stem=="low_wheel"||stem=="low_pinion";
                bool rotary=stem.EndsWith("_blank_cover",StringComparison.Ordinal)||stem.EndsWith("_through_cover",StringComparison.Ordinal)||
                    stem.EndsWith("_end_cover",StringComparison.Ordinal)||stem=="oil_retaining_ring"||stem=="vent_plug";
                var available=((Array)source.GetModelViewNames()??new string[0]).Cast<string>().ToArray();
                string modelPath=source.GetPathName();
                var frontNames=new[]{"*Front","*前视","*前视图"};
                var bottomNames=new[]{"*Bottom","*下视","*下视图","*仰视"};
                var rightNames=new[]{"*Right","*右视","*右视图"};
                var leftNames=new[]{"*Left","*左视","*左视图"};
                Func<string[],double,double,View> addView=(names,x,y)=>CreateDrawingView(drawing,modelPath,available,names,width*x,height*y);
                double lowerRow=firstAngle?.37:.80, upperRow=firstAngle?.80:.37;
                var views=new List<View>();
                View primary=addView(structural||vent!=null?bottomNames:gear||rotary||indicator!=null?rightNames:frontNames,
                    assembly?.25:detailedCasting?.34:structural?.32:shaft?.46:oilCover!=null?.30:indicator!=null?.35:vent!=null||gear?.54:.40,
                    vent!=null?.59:detailedHousing?(firstAngle?.77:.34):detailedCover?(firstAngle?.813:.37):
                    structural?(assembly?upperRow:firstAngle?.75:.39):gear?.73:indicator!=null||oilCover!=null?.61:.72);
                if(vent!=null)primary.Angle=Math.PI/2;
                else if(gear||rotary)primary.Angle=-Math.PI/2;
                views.Add(primary);
                if(assembly||(!structural&&!shaft&&!gear&&!rotary&&indicator==null)) {
                    var side=addView(firstAngle||oilCover!=null?leftNames:rightNames,assembly?.71:oilCover!=null?.72:.75,
                        structural?upperRow:oilCover!=null?.61:.72);
                    if(assembly)side.Angle=firstAngle?Math.PI/2:-Math.PI/2;
                    views.Add(side);
                }
                if(structural&&!assembly)views.Add(addView(frontNames,detailedCasting?.34:.32,
                    detailedHousing?(firstAngle?.407:.79):detailedCover?(firstAngle?.375:.813):firstAngle?.39:.75));
                if(rotary&&vent==null)primary.Position=new[]{width*.30,height*.65};
                doc.EditRebuild3();
                double scale=Double.PositiveInfinity;
                double slotWidth=width*(assembly?.38:structural?.50:shaft?.68:gear?.70:singleAxialSection||vent!=null?.60:.35);
                double slotHeight=height*(assembly?.32:structural?.31:shaft?.23:gear?.38:singleAxialSection||vent!=null?.57:.42);
                // The circular parent of an axial cut is temporary. X is the real axial thickness.
                double axial=0;
                if(singleAxialSection||gear) {
                    var bounds=(double[])((PartDoc)source).GetPartBox(true);
                    if(bounds!=null)axial=bounds[3]-bounds[0];
                }
                foreach(var view in views) {
                    var box=(double[])view.GetOutline();
                    double w=(box[2]-box[0])/view.ScaleDecimal,h=(box[3]-box[1])/view.ScaleDecimal;
                    if(singleAxialSection&&axial>0)w=axial;
                    if(gear&&axial>0)scale=Math.Min(scale,height*.15/axial);
                    if(w<=0||h<=0)throw new Exception(PluginLanguage.Text("无法读取视图范围。","Invalid view outline."));
                    scale=Math.Min(scale,Math.Min(slotWidth/w,slotHeight/h));
                }
                int numerator=1,denominator=0;
                for(int r=0;r<DrawingRatios.GetLength(0);r++) {
                    if((double)DrawingRatios[r,0]/DrawingRatios[r,1]>scale)continue;
                    numerator=DrawingRatios[r,0];
                    denominator=DrawingRatios[r,1];
                    break;
                }
                if(denominator==0)throw new Exception(PluginLanguage.Text("模型超出当前模板的可用图幅。","The model exceeds the available sheet area."));
                sheet.SetScale(numerator,denominator,true,true);
                foreach(var view in views)view.UseSheetScale=1;
                doc.EditRebuild3();
                var math=(MathUtility)app.GetMathUtility();
                View assemblySection=null;
                if(detailedPinion) {
                    var layers=(LayerMgr)doc.GetLayerManager();
                    string currentLayer=layers.GetCurrentLayer();
                    drawing.CreateLayer2(PinionDimensionPointsLayer,
                        PluginLanguage.Text("主动齿轮轴尺寸定位点","Pinion dimension points"),0,
                        (int)swLineStyles_e.swLineCONTINUOUS,(int)swLineWeights_e.swLW_THIN,true,false);
                    layers.SetCurrentLayer(currentLayer);
                    int inputDimension=(int)swUserPreferenceToggle_e.swInputDimValOnCreate;
                    bool promptForDimension=app.GetUserPreferenceToggle(inputDimension);
                    try {
                        if(promptForDimension)app.SetUserPreferenceToggle(inputDimension,false);
                        DrawShaftSections(doc,drawing,math,primary,parameters,stem,height);
                        DimensionPinionShaft(doc,drawing,math,primary,parameters.gears);
                    } finally {
                        if(promptForDimension)app.SetUserPreferenceToggle(inputDimension,true);
                    }
                    var pointLayer=layers.IGetLayer(PinionDimensionPointsLayer);
                    if(pointLayer!=null)pointLayer.Visible=false;
                    InsertGearData(doc,drawing,parameters.gears,parameters.gears.pinion_teeth,width*.86,height*.455,
                        swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_TopRight);
                } else if(indicator!=null)
                    DrawOilIndicatorViews(app,doc,drawing,math,primary,indicator,width,height);
                else if(oilCover!=null)
                    DrawOilCoverViews(app,doc,drawing,math,source,primary,views[1],oilCover);
                else if(vent!=null)
                    DrawVentPlugView(app,doc,drawing,math,source,primary,vent);
                else if(singleAxialSection) {
                    primary=CreateStandaloneAxialSection(doc,drawing,math,primary,width*.54,height*.59,
                        blankCover!=null||oilRing);
                    View section=primary;
                    WithDrawingDimensionLayers(app,doc,drawing,AxialSectionDimensionLayer,
                        PluginLanguage.Text("剖视尺寸定位点","Section dimension points"),AxialSectionCenterlineLayer,
                        PluginLanguage.Text("剖视中心线","Section centerline"),()=>{
                            if(oilRing)DimensionOilRetainingRing(doc,drawing,math,section,parameters);
                            else if(blankCover!=null)DimensionBlankCoverSection(doc,drawing,math,section,blankCover,lowSpeedCover);
                            else DimensionThroughCoverSection(doc,drawing,math,section,throughCover);
                        });
                    views.Clear();
                }
                else if(detailedDrivenShaft)
                    WithDrawingDimensionLayers(app,doc,drawing,DrivenShaftDimensionLayer,
                        PluginLanguage.Text("从动轴尺寸定位点","Driven shaft dimension points"),DrivenShaftAxisLayer,
                        PluginLanguage.Text("从动轴中心线","Driven shaft centerline"),()=>{
                            DrawShaftSections(doc,drawing,math,primary,parameters,stem,height,width);
                            DimensionDrivenShaft(doc,drawing,math,primary,parameters.shaft_segments,parameters.keyways);
                        });
                else if(shaft)DrawShaftSections(doc,drawing,math,primary,parameters,stem,height);
                else if(gear||rotary) {
                    var section=CreateDrawingSection(doc,drawing,math,primary,new[]{0.0,0,0},0,
                        width*(gear?.54:.65),height*(gear?.36:.65),"A",swCreateSectionViewAtOptions_e.swCreateSectionView_NotAligned);
                    if(gear&&(parameters.schema_version==5||parameters.gears!=null)) {
                        var pair=parameters.schema_version==5?(stem=="high_wheel"?parameters.two_stage.high_pair:parameters.two_stage.low_pair):null;
                        double bore=pair==null?parameters.gears.driven_bore:stem=="low_pinion"?pair.pinion_bore:pair.wheel_bore;
                        double faceWidth=pair==null?parameters.gears.driven_width:stem=="low_pinion"?pair.pinion_width:pair.wheel_width;
                        double module=pair==null?parameters.gears.module:pair.module;
                        int teeth=pair==null?parameters.gears.driven_teeth:stem=="low_pinion"?pair.pinion_teeth:pair.wheel_teeth;
                        double helix=pair==null?parameters.gears.helix_angle:pair.helix_angle;
                        AddGearBoreDimension(doc,primary,M(bore),detailedDrivenGear);
                        var points=DrawingVertices(section);
                        var first=points.OrderBy(point=>point.position[0]).FirstOrDefault();
                        if(first!=null) {
                            var last=points.Where(point=>Math.Abs(point.position[1]-first.position[1])<1e-6&&
                                Math.Abs(point.position[2]-first.position[2])<1e-6).OrderByDescending(point=>point.position[0]).First();
                            var bounds=(double[])section.GetOutline();
                            if(Math.Abs(last.position[0]-first.position[0]-M(faceWidth))<1e-6)
                                AddDrawingDimension(doc,section,first.entity,last.entity,bounds[2]+.008,(bounds[1]+bounds[3])/2,false);
                        }
                        if(detailedDrivenGear)
                            DrawDrivenGearFace(app,doc,drawing,math,primary,parameters.gears);
                        else AddGearPitchCircle(doc,drawing,math,primary,M(module*teeth/(2*Math.Cos(helix*Math.PI/180))));
                    }
                } else if(detailedCover) {
                    DrawHousingCoverDetails(app,doc,drawing,math,source,primary,views[1],parameters,width,height,firstAngle);
                } else if(detailedHousing) {
                    DrawLowerHousingDetails(app,doc,drawing,math,source,primary,views[1],parameters,width,height,firstAngle,addView,leftNames);
                } else if(structural&&(parameters.schema_version==5||parameters.assembly_layout!=null)) {
                    double axisHeight=parameters.schema_version==5?parameters.two_stage.housing.axis_height:parameters.assembly_layout.axis_height;
                    double centerX=parameters.schema_version==5?TShaft(parameters.two_stage,"output").center_x:parameters.assembly_layout.low_center_x;
                    var sectionParent=assembly?primary:views[1];
                    var uncut=assembly?((object[])((AssemblyDoc)source).GetComponents(true)??new object[0]).Cast<Component2>()
                        .Where(component=>{
                            string name=ModelPresentation.ModelId(component.GetPathName());
                            return name.EndsWith("_shaft",StringComparison.OrdinalIgnoreCase)||name.StartsWith("gb_",StringComparison.OrdinalIgnoreCase)||
                                name.StartsWith("key_",StringComparison.OrdinalIgnoreCase)||name.IndexOf("_key_",StringComparison.OrdinalIgnoreCase)>=0;
                        }).ToArray():null;
                    var section=CreateDrawingSection(doc,drawing,math,sectionParent,
                        // The mating faces coincide at the shaft datum. Cut just into the lower half to hatch its flange.
                        new[]{M(centerX),0,assembly?M(axisHeight)-.0001:0},assembly?0:1,
                        width*(assembly?.25:.75),height*(assembly?lowerRow:firstAngle?.75:.39),"A",
                        assembly?swCreateSectionViewAtOptions_e.swCreateSectionView_ExcludeFasteners:
                            swCreateSectionViewAtOptions_e.swCreateSectionView_NotAligned,uncut);
                    if(assembly)assemblySection=section;
                }
                var schedule=DrawingDimensions(parameters,stem,assembly);
                if(!assembly&&schedule.Length>0) {
                    drawing.ActivateView("");
                    doc.ClearSelection2(true);
                    var note=doc.InsertNote(schedule) as Note;
                    if(note==null||!((Annotation)note.GetAnnotation()).SetPosition2(width*.08,height*.22,0))
                        throw new Exception(PluginLanguage.Text("无法放置关键尺寸说明。","Could not place the dimension note."));
                }
                for(int index=0;index<views.Count;index++)
                    views[index].SetName2(PluginLanguage.Text("工程图视图 ","Drawing View ")+(index+1));
                int quantity;
                quantities.TryGetValue(model,out quantity);
                double titleTop=FillDrawingTitle(doc,drawing,source,primary,stem,assembly,width,height,numerator,denominator,quantity,numbers);
                if(detailedDrivenGear)
                    InsertGearData(doc,drawing,parameters.gears,parameters.gears.driven_teeth,width>height?width-Math.Min(.18,width*.48)-.011:width-.012,width>height?.016:Math.Max(.063,titleTop+.003),
                        swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_BottomRight);
                string warning="";
                if(assembly) {
                    views[1].AlignWithView((int)swAlignViewTypes_e.swAlignViewHorizontalOrigin,primary);
                    if(assemblySection!=null)views.Add(assemblySection);
                    var sourceComponents=AssemblySourceComponents((AssemblyDoc)source);
                    int inputDimension=(int)swUserPreferenceToggle_e.swInputDimValOnCreate;
                    bool promptForDimension=app.GetUserPreferenceToggle(inputDimension);
                    try {
                        if(promptForDimension)app.SetUserPreferenceToggle(inputDimension,false);
                        AddAssemblyDrawingDetails(doc,drawing,math,views,parameters,sourceComponents);
                    } finally {
                        if(promptForDimension)app.SetUserPreferenceToggle(inputDimension,true);
                    }
                    if(assemblySection!=null)DrawAssemblyGearMeshes(doc,drawing,math,assemblySection,parameters,sourceComponents);
                    var bom=InsertDrawingBom(doc,drawing,primary,parameters,numbers,width,height,titleTop);
                    warning=InsertAssemblyItemNumbers(doc,drawing,math,bom,views,sourceComponents,width,height);
                }
                RemoveDrawingWeightValues(doc,drawing);
                doc.EditRebuild3();
                SaveDrawingCopy(doc,ModelPresentation.OutputPath(output,stem+".SLDDRW"));
                return warning;
            } finally {
                if(doc!=null)app.CloseDoc(doc.GetTitle());
                if(existing==null&&sourceTitle!=null)app.CloseDoc(sourceTitle);
            }
        }

        static View CreateDrawingView(DrawingDoc drawing,string path,string[] available,string[] names,double x,double y) {
            var candidates=available.Where(name=>names.Contains(name,StringComparer.OrdinalIgnoreCase)).Concat(names).Distinct();
            foreach(string name in candidates) {
                var view=drawing.CreateDrawViewFromModelView3(path,name,x,y,0);
                if(view!=null)return view;
            }
            throw new Exception(PluginLanguage.Text("创建模型视图失败 ","Could not create model view ")+String.Join(" / ",names)+PluginLanguage.Text("。模型可用视图：",". Available model views: ")+String.Join("、",available));
        }

        static IDictionary<string,int> ReadDrawingQuantities(SldWorks app,string assemblyPath) {
            var counts=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            if(assemblyPath==null)return counts;
            var existing=app.GetOpenDocumentByName(assemblyPath) as ModelDoc2;
            var source=existing;
            try {
                int errors=0,warnings=0;
                if(source==null)source=app.OpenDoc6(assemblyPath,2,
                    (int)(swOpenDocOptions_e.swOpenDocOptions_Silent|swOpenDocOptions_e.swOpenDocOptions_ReadOnly),
                    "",ref errors,ref warnings) as ModelDoc2;
                if(source==null||errors!=0||source.GetSaveFlag())return counts;
                foreach(Component2 component in ((AssemblyDoc)source).GetComponents(false) as object[]??new object[0]) {
                    string path=component.GetPathName();
                    if(component.IsSuppressed()||component.ExcludeFromBOM||String.IsNullOrEmpty(path))continue;
                    int count;counts.TryGetValue(path,out count);counts[path]=count+1;
                }
            } finally {
                if(existing==null&&source!=null)app.CloseDoc(source.GetTitle());
            }
            return counts;
        }

        static string DrawingProperty(ModelDoc2 model,string configuration,params string[] names) {
            if(model==null)return "";
            foreach(string config in new[]{configuration??"",""}.Distinct()) {
                var properties=model.Extension.CustomPropertyManager[config];
                foreach(string key in names) {
                    string raw,resolved;bool wasResolved,linked;
                    properties.Get6(key,false,out raw,out resolved,out wasResolved,out linked);
                    if(!String.IsNullOrWhiteSpace(resolved)&&!resolved.StartsWith("$PRP",StringComparison.OrdinalIgnoreCase)&&
                        !resolved.Contains("未指定")&&!resolved.Contains("图样代号")&&!resolved.Contains("图样名称")&&
                        resolved.IndexOf("<not specified>",StringComparison.OrdinalIgnoreCase)<0&&
                        resolved.IndexOf("<unspecified>",StringComparison.OrdinalIgnoreCase)<0)
                        return resolved.Trim();
                }
            }
            return "";
        }

        static string DrawingNumber(ModelDoc2 model,string configuration,string id,IDictionary<string,string> numbers) {
            string assigned=DrawingProperty(model,configuration,"Drawing Number","代号","图号","标准号","Standard Number","Part Number");
            if(assigned.Any(Char.IsDigit)&&!assigned.Contains("_")&&
                !String.Equals(assigned,id,StringComparison.OrdinalIgnoreCase)&&
                !String.Equals(assigned,DrawingItemName(id),StringComparison.OrdinalIgnoreCase))return assigned;
            string generated;
            return numbers.TryGetValue(id,out generated)?generated:"";
        }

        static string DrawingMaterial(ModelDoc2 model,string configuration) {
            string material=DrawingProperty(model,configuration,"Material","材料");
            var part=model as PartDoc;
            if(material.Length==0&&part!=null) {
                string database;
                material=part.GetMaterialPropertyName2(configuration,out database)??"";
            }
            if(material.Contains("未指定")||material.IndexOf("<not specified>",StringComparison.OrdinalIgnoreCase)>=0||
                material.IndexOf("<unspecified>",StringComparison.OrdinalIgnoreCase)>=0)material="";
            return MaterialCatalog.DisplayName(material);
        }

        static double FillDrawingTitle(ModelDoc2 doc,DrawingDoc drawing,ModelDoc2 source,View view,string id,bool assembly,
            double width,double height,int numerator,int denominator,int quantity,IDictionary<string,string> numbers) {
            string configuration=view.ReferencedConfiguration;
            string number=DrawingNumber(source,configuration,id,numbers);
            string material=assembly?"":DrawingMaterial(source,configuration);
            string name=DrawingItemName(id);
            string count=quantity>0?quantity.ToString():"";
            string designer=DrawingProperty(source,configuration,"Designed by","设计");
            string checker=DrawingProperty(source,configuration,"Checked by","校核");
            var fields=new[] {
                new[]{"名称","Drawing title",name},new[]{"代号","Drawing number",number},
                new[]{"材料","Material",material},new[]{"共X张","Sheet count","1"},new[]{"第X张","Sheet number","1"},
                new[]{"零件号","Quantity",count},new[]{"设计","Designed by",designer},new[]{"校核","Checked by",checker},
                new[]{"审核","Reviewed by",DrawingProperty(source,configuration,"Reviewed by","审核")}
            };
            var properties=doc.Extension.CustomPropertyManager[""];
            var links=new Dictionary<string,string>();
            foreach(var field in fields) {
                string key=PluginLanguage.Text(field[0],field[1]);
                properties.Add3(key,(int)swCustomInfoType_e.swCustomInfoText,field[2],(int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
                links.Add("$PRPSHEET:\""+field[0]+"\"","$PRP:\""+key+"\"");
            }
            var sheetView=(View)drawing.GetFirstView();
            var present=new HashSet<string>();
            double top=height*.17;
            for(var note=sheetView.IGetFirstNote();note!=null;note=note.IGetNext()) {
                if(links.ContainsKey(note.PropertyLinkedText))present.Add(note.PropertyLinkedText);
            }
            if(present.Contains("$PRPSHEET:\"名称\"")&&present.Contains("$PRPSHEET:\"代号\"")) {
                drawing.EditTemplate();
                try {
                    var fieldsToClear=new List<Annotation>();
                    for(var note=sheetView.IGetFirstNote();note!=null;note=note.IGetNext()) {
                        string linked=note.PropertyLinkedText,replacement;
                        if(!links.TryGetValue(linked,out replacement))continue;
                        var annotation=(Annotation)note.GetAnnotation();
                        var position=(double[])annotation.GetPosition();
                        // The sheet format repeats the drawing number in an inverted box at the top left.
                        if(linked=="$PRPSHEET:\"代号\""&&position[0]<width/3&&position[1]>height*.85) {
                            fieldsToClear.Add(annotation);
                            continue;
                        }
                        if(!assembly&&linked=="$PRPSHEET:\"材料\"")replacement=PluginLanguage.Text("材料 ","Material ")+replacement;
                        if(!assembly&&linked=="$PRPSHEET:\"零件号\"")replacement=PluginLanguage.Text("件数 ","Qty. ")+replacement;
                        note.PropertyLinkedText=replacement;
                        if(position[0]>width*.5)top=Math.Max(top,position[1]+.008);
                    }
                    foreach(var annotation in fieldsToClear) {
                        doc.ClearSelection2(true);
                        if(!annotation.Select3(false,null)||!doc.Extension.DeleteSelection2(0))
                            throw new Exception(PluginLanguage.Text("无法清空图纸格式中的注解。","Could not clear a sheet format annotation."));
                    }
                    doc.ClearSelection2(true);
                    return top;
                } finally { drawing.EditSheet(); }
            }

            // A drawing template without the GB title fields gets a native editable table.
            var table=drawing.InsertTableAnnotation2(false,width-.006,.055,
                (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_TopRight,"",4,4);
            if(table==null)throw new Exception(PluginLanguage.Text("无法插入零件标题栏。","Could not insert the drawing title block."));
            double tableWidth=Math.Min(.18,width*.48);
            for(int column=0;column<4;column++)table.SetColumnWidth(column,tableWidth/4,0);
            table.MergeCells(0,0,0,3);
            string[][] rows={
                new[]{name},
                new[]{PluginLanguage.Text("代号","Drawing No."),number,PluginLanguage.Text("比例","Scale"),numerator+":"+denominator},
                new[]{PluginLanguage.Text("材料","Material"),material,PluginLanguage.Text("件数","Qty."),count},
                new[]{PluginLanguage.Text("设计","Designed by"),designer,PluginLanguage.Text("校核","Checked by"),checker}
            };
            for(int row=0;row<rows.Length;row++)
                for(int column=0;column<rows[row].Length;column++)table.set_Text2(row,column,true,rows[row][column]);
            FormatDrawingTable(table,.003,.008);
            return .055;
        }

        static readonly Regex DrawingWeightProperty=new Regex(
            @"\$PRP\w*\s*:\s*""(?:SW-)?(?:Mass|Weight|质量|重量)(?:\s*\([^""]*\))?\s*""",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

        static IEnumerable<Note> DrawingWeightNotes(View view) {
            for(var note=view.IGetFirstNote();note!=null;note=note.IGetNext())
                if(DrawingWeightProperty.IsMatch(note.PropertyLinkedText??""))yield return note;
        }

        static int RemoveDrawingWeightValues(ModelDoc2 doc,DrawingDoc drawing) {
            var sheetView=(View)drawing.GetFirstView();
            int changed=0;
            if(DrawingWeightNotes(sheetView).Any()) {
                drawing.EditTemplate();
                try {
                    changed+=ClearDrawingWeightNotes(doc,(View)drawing.GetFirstView());
                } finally {drawing.EditSheet();}
            }
            for(var view=(View)drawing.GetFirstView();view!=null;view=view.IGetNextView()) {
                changed+=ClearDrawingWeightNotes(doc,view);
                if(DrawingWeightNotes(view).Any())
                    throw new Exception(PluginLanguage.Text("无法清空图纸的重量数值。","Could not clear the drawing weight value."));
            }
            return changed;
        }

        static int ClearDrawingWeightNotes(ModelDoc2 doc,View view) {
            int changed=0;
            foreach(var note in DrawingWeightNotes(view).ToArray()) {
                string remaining=DrawingWeightProperty.Replace(note.PropertyLinkedText,"");
                if(!String.IsNullOrWhiteSpace(remaining)) {
                    note.PropertyLinkedText=remaining;
                    changed++;
                    continue;
                }
                doc.ClearSelection2(true);
                if(((Annotation)note.GetAnnotation()).Select3(false,null)&&doc.Extension.DeleteSelection2(0))changed++;
            }
            doc.ClearSelection2(true);
            return changed;
        }

        static string DrawingItemName(string id) {
            if(!PluginLanguage.English)return ModelPresentation.ChineseName(id);
            return String.Join(" ",id.Split('_').Select(word=>word.Length==0?word:Char.ToUpperInvariant(word[0])+word.Substring(1)));
        }

        static BomTableAnnotation InsertDrawingBom(ModelDoc2 doc,DrawingDoc drawing,View view,Parameters parameters,
            IDictionary<string,string> numbers,double width,double height,double titleTop) {
            drawing.ActivateView("");
            doc.ClearSelection2(true);
            const int bottomRight=(int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_BottomRight;
            var sheet=(Sheet)drawing.GetCurrentSheet();
            var anchor=sheet.get_TableAnchor((int)swTableAnnotationType_e.swTableAnnotation_BillOfMaterials);
            var anchorPoint=anchor==null?null:anchor.Position as double[];
            double right=anchorPoint==null?width-.006:anchorPoint[0];
            double bottom=anchorPoint==null?titleTop:anchorPoint[1];
            var bom=view.InsertBomTable4(anchorPoint!=null,right,bottom,bottomRight,
                (int)swBomType_e.swBomType_PartsOnly,view.ReferencedConfiguration,"",false,0,false);
            if(bom==null)throw new Exception(PluginLanguage.Text("无法插入总装明细栏。","Could not insert the assembly bill of materials."));
            var table=(TableAnnotation)bom;
            // Start with the stock item, part-number and quantity columns.
            for(int column=table.ColumnCount-1;column>=0;column--) {
                var type=(swTableColumnTypes_e)table.GetColumnType2(column,true);
                if(type!=swTableColumnTypes_e.swBomTableColumnType_PartNumber&&
                    type!=swTableColumnTypes_e.swBomTableColumnType_ItemNumber&&
                    type!=swTableColumnTypes_e.swBomTableColumnType_Quantity)table.DeleteColumn(column);
            }
            const int append=(int)swTableItemInsertPosition_e.swTableItemInsertPosition_Last;
            const int before=(int)swTableItemInsertPosition_e.swTableItemInsertPosition_Before;
            if(table.ColumnCount!=3||!table.InsertColumn2(before,2,"Name",0)||
                !table.InsertColumn2(append,0,"Material",0)||!table.InsertColumn2(append,0,"Remarks",0))
                throw new Exception(PluginLanguage.Text("无法配置明细栏列。","Could not configure the bill of materials columns."));
            table.SetColumnType2(1,(int)swTableColumnTypes_e.swTableColumnType_UserDefined,true);
            table.SetHeader((int)swTableHeaderPosition_e.swTableHeader_Bottom,1);
            string[] titles={PluginLanguage.Text("序号","Item"),PluginLanguage.Text("代号","Drawing No."),
                PluginLanguage.Text("名称","Name"),PluginLanguage.Text("数量","Qty."),
                PluginLanguage.Text("材料","Material"),PluginLanguage.Text("备注","Remarks")};
            double[] fractions={.07,.27,.29,.075,.125,.17};
            double tableWidth=DrawingBomWidth(sheet,right,bottom,Math.Min(.180,width*.46));
            for(int column=0;column<titles.Length;column++) {
                table.SetColumnTitle(column,titles[column]);
                table.SetColumnWidth(column,tableWidth*fractions[column],0);
            }
            var configuration=view.ReferencedConfiguration;
            var bearings=parameters.schema_version==5
                ? parameters.two_stage.bearings.ToDictionary(b=>b.name+"_bearing",b=>b.catalog_name,StringComparer.OrdinalIgnoreCase)
                : (parameters.bearings??new BearingSpec[0]).ToDictionary(b=>b.name,b=>b.catalog_name,StringComparer.OrdinalIgnoreCase);
            for(int row=0;row<table.RowCount-1;row++) {
                var component=(bom.GetComponents2(row,configuration) as object[]??new object[0]).OfType<Component2>().FirstOrDefault();
                if(component==null)continue;
                var model=component.GetModelDoc2() as ModelDoc2;
                string id=ModelPresentation.ModelId(component.GetPathName());
                string config=component.ReferencedConfiguration;
                string remarks=DrawingProperty(model,config,"Remarks","备注");
                if(remarks.Length==0)bearings.TryGetValue(id,out remarks);
                string standard=DrawingProperty(model,config,"Standard Number","标准号");
                if(standard.Length==0)standard=AssemblyStandardNumber(id);
                table.set_Text2(row,1,true,standard??DrawingNumber(model,config,id,numbers));
                table.set_Text2(row,2,true,DrawingItemName(id));
                table.set_Text2(row,4,true,DrawingMaterial(model,config));
                table.set_Text2(row,5,true,remarks??"");
            }
            double rowHeight=Math.Max(.0033,Math.Min(.004,(height*.65-bottom)/table.RowCount));
            FormatDrawingTable(table,Math.Min(.0024,rowHeight-.001),rowHeight);
            double actualHeight=Enumerable.Range(0,table.RowCount).Sum(row=>table.GetRowHeight(row));
            if(actualHeight+bottom>height-.010)
                throw new Exception(PluginLanguage.Text("明细栏超出当前页面，请选择更大的工程图模板。","The bill of materials exceeds the sheet. Choose a larger drawing template."));
            if(anchorPoint==null&&!table.GetAnnotation().SetPosition2(right,bottom,0))
                throw new Exception(PluginLanguage.Text("无法定位装配图明细栏。","Could not position the bill of materials."));
            return bom;
        }

        static void FormatDrawingTable(TableAnnotation table,double textHeight,double rowHeight) {
            var format=table.GetTextFormat();
            format.TypeFaceName=PluginLanguage.Text("Microsoft YaHei","Arial");
            format.CharHeight=textHeight;
            for(int row=0;row<table.RowCount;row++) {
                table.SetRowVerticalGap(row,.00035);
                for(int column=0;column<table.ColumnCount;column++)
                    table.SetCellTextFormat(row,column,false,format);
                table.SetRowHeight(row,rowHeight,(int)swTableRowColSizeChangeBehavior_e.swTableRowColChange_TableSizeCanChange);
            }
        }

        static string AssemblyStandardNumber(string id) {
            if(id.StartsWith("gb_hex_bolt_")||id.StartsWith("two_hex_bolt_"))return "GB/T 5782";
            if(id.StartsWith("gb_hex_nut_"))return "GB/T 6170";
            if(id.StartsWith("gb_spring_washer_"))return "GB/T 93";
            if(id.StartsWith("gb_flat_washer_")||id.StartsWith("two_flat_washer_"))return "GB/T 97.1";
            if(id.StartsWith("gb_pan_screw_"))return "GB/T 818";
            if(id.StartsWith("two_socket_screw_"))return "GB/T 70.1";
            if(id.StartsWith("gb_jack_bolt_"))return "GB/T 5781";
            if(id.StartsWith("gb_taper_pin_"))return "GB/T 117";
            if(id.StartsWith("gb_o_ring_"))return "GB/T 3452.1";
            if(id.StartsWith("key_")||id.Contains("_key_"))return "GB/T 1096";
            if(id.EndsWith("_bearing",StringComparison.Ordinal))return "GB/T 276";
            return null;
        }

        static double DrawingBomWidth(Sheet sheet,double x,double y,double fallback) {
            var sketch=sheet.GetTemplateSketch();
            if(sketch==null)return fallback;
            foreach(var line in (sketch.GetSketchSegments() as object[]??new object[0]).OfType<SketchLine>()) {
                var a=(SketchPoint)line.GetStartPoint2();
                var b=(SketchPoint)line.GetEndPoint2();
                var left=Math.Min(a.X,b.X);
                if(Math.Abs(a.Y-y)<1e-5&&Math.Abs(b.Y-y)<1e-5&&Math.Abs(Math.Max(a.X,b.X)-x)<1e-5&&x-left>.08)
                    return x-left;
            }
            return fallback;
        }

        static T[] VisibleAssemblyEntities<T>(View view,Component2 component,swViewEntityType_e type) where T:class {
            return (view.GetVisibleEntities2(component,(int)type) as object[]??new object[0]).OfType<T>().ToArray();
        }

        static Component2[] VisibleAssemblyComponents(View view) {
            return (view.GetVisibleComponents() as object[]??new object[0]).OfType<Component2>().ToArray();
        }

        static Func<double[],double[]> AssemblyDrawingProjection(View view,Component2 component) {
            var transform=component.GetTotalTransform(false)??component.Transform2;
            var viewMatrix=(double[])view.ModelToViewTransform.ArrayData;
            var componentMatrix=transform==null?null:(double[])transform.ArrayData;
            return point=>{
                if(componentMatrix!=null)point=HTransformPoint(componentMatrix,point[0],point[1],point[2]);
                return HTransformPoint(viewMatrix,point[0]*viewMatrix[12],point[1]*viewMatrix[12],point[2]*viewMatrix[12]);
            };
        }

        static string AssemblyInstanceKey(Component2 component) {
            return component.GetPathName()+"|"+component.Name2.Split('/').Last();
        }

        static IDictionary<string,Component2> AssemblySourceComponents(AssemblyDoc assembly) {
            return (assembly.GetComponents(false) as object[]??new object[0]).OfType<Component2>()
                .GroupBy(AssemblyInstanceKey,StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group=>group.Key,group=>group.First(),StringComparer.OrdinalIgnoreCase);
        }

        static Component2 SourceComponent(IDictionary<string,Component2> sources,Component2 drawingComponent) {
            Component2 source;
            return sources.TryGetValue(AssemblyInstanceKey(drawingComponent),out source)?source:drawingComponent;
        }

        static void AddAssemblyDrawingDetails(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,IList<View> views,
            Parameters parameters,IDictionary<string,Component2> sources) {
            var front=views[0];
            var side=views[1];
            string[] shaftIds=parameters.schema_version==5
                ?new[]{"input_shaft","intermediate_shaft","output_shaft"}:new[]{"drive_gear_shaft","driven_shaft"};
            double[] stations=parameters.schema_version==5
                ?shaftIds.Select(id=>TShaft(parameters.two_stage,id.Replace("_shaft","")).center_x).ToArray()
                :parameters.assembly_layout==null?new double[0]:new[]{parameters.assembly_layout.high_center_x,parameters.assembly_layout.low_center_x};
            if(stations.Length==0)return;
            double axisHeight=parameters.schema_version==5?parameters.two_stage.housing.axis_height:parameters.assembly_layout.axis_height;
            var components=VisibleAssemblyComponents(front).Select(c=>SourceComponent(sources,c))
                .Select(c=>new { id=ModelPresentation.ModelId(c.GetPathName()),box=c.GetBox(false,false) as double[]})
                .Where(c=>c.box!=null).ToArray();
            var fasteners=components.Where(c=>c.id.StartsWith("gb_hex_bolt_")||c.id.StartsWith("two_hex_bolt_")||
                c.id.StartsWith("two_socket_screw_m6")).Select(c=>c.box).OrderBy(box=>box[0]).ToArray();
            var regions=new List<double[]>();
            if(fasteners.Length>0) {
                regions.Add(fasteners.First());
                if(fasteners.Last()[0]-fasteners.First()[0]>.026)regions.Add(fasteners.Last());
            }
            regions.AddRange(components.Where(c=>c.id=="inspection_cover"||c.id=="two_inspection_plate"||c.id=="oil_level_cover")
                .Select(c=>c.box));
            double nearY=components.Select(c=>c.box[1]).DefaultIfEmpty(0).Min();
            foreach(var box in regions)AddAssemblyBreakout(doc,drawing,math,front,box,nearY);
            doc.EditRebuild3();

            const string layer="ReducerAssemblyAxes";
            drawing.CreateLayer2(layer,PluginLanguage.Text("轴系中心线","Shaft centerlines"),0,(int)swLineStyles_e.swLineCENTER,
                (int)swLineWeights_e.swLW_THIN,true,true);
            foreach(var view in views) {
                var bounds=(double[])view.GetOutline();
                var axis=DrawingPoint(math,view,new[]{0.0,0,M(axisHeight)});
                double extra=.002;
                if(view==front||view==side)
                    AddAssemblyCenterline(doc,drawing,math,view,layer,bounds[0]-extra,axis[1],bounds[2]+extra,axis[1]);
                if(view!=side) {
                    foreach(double station in stations) {
                        double x=DrawingPoint(math,view,new[]{M(station),0,M(axisHeight)})[0];
                        double half= .012;
                        AddAssemblyCenterline(doc,drawing,math,view,layer,x,view==front?axis[1]-half:bounds[1]-extra,
                            x,view==front?axis[1]+half:bounds[3]+extra);
                    }
                }
            }
            AddAssemblyEnvelopeDimensions(doc,drawing,math,front,sources,false);
            AddAssemblyEnvelopeDimensions(doc,drawing,math,side,sources,true);
            AddAssemblyAxisDimensions(doc,math,front,sources,stations,axisHeight);
        }

        static void AddAssemblyCenterline(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,string layer,
            double x1,double y1,double x2,double y2) {
            doc.ClearSelection2(true);
            if(!drawing.ActivateView(view.GetName2()))return;
            var transform=((Sketch)view.GetSketch()).ModelToSketchTransform;
            var a=DrawingSketchPoint(math,transform,x1,y1);
            var b=DrawingSketchPoint(math,transform,x2,y2);
            var line=doc.SketchManager.CreateLine(a[0],a[1],0,b[0],b[1],0);
            if(line!=null) {
                line.Layer=layer;
                line.Style=(int)swLineStyles_e.swLineCENTER;
            }
        }

        static void AddAssemblyBreakout(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,double[] box,double frontY) {
            var center=DrawingPoint(math,view,new[]{(box[0]+box[3])/2,(box[1]+box[4])/2,(box[2]+box[5])/2});
            double depth=(box[1]+box[4])/2-frontY;
            if(depth<=.001)return;
            double radiusX=Math.Min(.014,Math.Max(.006,(box[3]-box[0])*view.ScaleDecimal*.68));
            double radiusY=Math.Min(.018,Math.Max(.005,(box[5]-box[2])*view.ScaleDecimal*.70));
            var outline=new[]{-1.0,0,-.81,-.67,-.35,-1,.18,-.86,.68,-.98,1.0,-.35,
                .86,.26,.94,.76,.37,1.0,-.16,.85,-.72,.93,-1.0,0};
            var points=new double[outline.Length/2*3];
            var transform=((Sketch)view.GetSketch()).ModelToSketchTransform;
            for(int i=0;i<outline.Length/2;i++) {
                var p=DrawingSketchPoint(math,transform,center[0]+outline[2*i]*radiusX,center[1]+outline[2*i+1]*radiusY);
                points[3*i]=p[0]; points[3*i+1]=p[1];
            }
            doc.ClearSelection2(true);
            if(!drawing.ActivateView(view.GetName2()))return;
            var profile=(SketchSegment)doc.SketchManager.CreateSpline(points);
            doc.ClearSelection2(true);
            if(profile!=null&&profile.Select4(false,null)&&!drawing.CreateBreakOutSection(depth)) {
                doc.ClearSelection2(true);
                if(profile.Select4(false,null))doc.Extension.DeleteSelection2(0);
            }
            doc.ClearSelection2(true);
        }

        static void AddAssemblyEnvelopeDimensions(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,
            IDictionary<string,Component2> sources,bool side) {
            var bounds=(double[])view.GetOutline();
            var x=AssemblyExtremePoints(view,sources,0);
            if(x!=null)AddEnvelopeReferenceDimension(doc,drawing,math,view,x,(bounds[0]+bounds[2])/2,
                side?bounds[3]+.007:bounds[1]-.017,true);
            if(side) {
                var y=AssemblyExtremePoints(view,sources,1);
                if(y!=null)AddEnvelopeReferenceDimension(doc,drawing,math,view,y,bounds[2]+.009,(bounds[1]+bounds[3])/2,false);
            }
        }

        static double[][] AssemblyExtremePoints(View view,IDictionary<string,Component2> sources,int axis) {
            double[] min=null,max=null;
            foreach(var component in sources.Values) {
                if(component.IsSuppressed()||component.IsHidden(true))continue;
                var part=component.GetModelDoc2() as PartDoc;
                if(part==null)continue;
                var project=AssemblyDrawingProjection(view,component);
                var origin=project(new double[3]);
                double[] direction={project(new[]{1.0,0,0})[axis]-origin[axis],
                    project(new[]{0,1.0,0})[axis]-origin[axis],project(new[]{0,0,1.0})[axis]-origin[axis]};
                foreach(var body in (part.GetBodies2((int)swBodyType_e.swSolidBody,true) as object[]??new object[0]).OfType<Body2>()) {
                    double x,y,z;
                    if(body.GetExtremePoint(-direction[0],-direction[1],-direction[2],out x,out y,out z)) {
                        var p=project(new[]{x,y,z});
                        if(min==null||p[axis]<min[axis])min=p;
                    }
                    if(body.GetExtremePoint(direction[0],direction[1],direction[2],out x,out y,out z)) {
                        var p=project(new[]{x,y,z});
                        if(max==null||p[axis]>max[axis])max=p;
                    }
                }
            }
            return min==null||max==null?null:new[]{min,max};
        }

        static DisplayDimension AddEnvelopeReferenceDimension(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,double[][] endpoints,
            double x,double y,bool horizontal,string pointLayer=null,bool aligned=false) {
            doc.ClearSelection2(true);
            if(!drawing.ActivateView(view.GetName2()))return null;
            var transform=((Sketch)view.GetSketch()).ModelToSketchTransform;
            var a=DrawingSketchPoint(math,transform,endpoints[0][0],endpoints[0][1]);
            var b=DrawingSketchPoint(math,transform,endpoints[1][0],endpoints[1][1]);
            var direction=DrawingSketchPoint(math,transform,endpoints[0][0]+(horizontal?.001:0),
                endpoints[0][1]+(horizontal?0:.001));
            bool sketchHorizontal=Math.Abs(direction[0]-a[0])>Math.Abs(direction[1]-a[1]);
            var manager=doc.SketchManager;
            bool addToDatabase=manager.AddToDB;
            SketchPoint[] points;
            try {
                manager.AddToDB=true;
                points=new[]{manager.CreatePoint(a[0],a[1],0),manager.CreatePoint(b[0],b[1],0)};
            } finally {manager.AddToDB=addToDatabase;}
            doc.ClearSelection2(true);
            if(points[0]==null||points[1]==null)return null;
            DisplayDimension result=null;
            if(points[0].Select4(false,null)&&points[1].Select4(true,null)) {
                var dimension=(aligned?doc.AddDimension2(x,y,0):
                    sketchHorizontal?doc.AddHorizontalDimension2(x,y,0):doc.AddVerticalDimension2(x,y,0)) as DisplayDimension;
                if(dimension!=null) {
                    int axis=horizontal?0:1;
                    double expected=Math.Abs(endpoints[1][axis]-endpoints[0][axis])/view.ScaleDecimal;
                    var value=dimension.GetDimension2(0);
                    if(Math.Abs(value.SystemValue-expected)<1e-5) {
                        value.DrivenState=(int)swDimensionDrivenState_e.swDimensionDriven;
                        result=dimension;
                        if(pointLayer!=null) {
                            points[0].Layer=pointLayer;
                            points[1].Layer=pointLayer;
                        }
                    }
                    else if(((Annotation)dimension.GetAnnotation()).Select3(false,null))doc.Extension.DeleteSelection2(0);
                }
            }
            doc.ClearSelection2(true);
            return result;
        }

        static void AddAssemblyAxisDimensions(ModelDoc2 doc,MathUtility math,View view,IDictionary<string,Component2> sources,
            double[] stations,double axisHeight) {
            var circles=VisibleAssemblyComponents(view).Where(component=>{
                string id=ModelPresentation.ModelId(component.GetPathName());
                return id.EndsWith("_shaft")||id.EndsWith("_cover");
            }).SelectMany(component=>{
                var project=AssemblyDrawingProjection(view,SourceComponent(sources,component));
                return VisibleAssemblyEntities<Edge>(view,component,swViewEntityType_e.swViewEntityType_Edge)
                    .Select(edge=>new { edge,curve=edge.IGetCurve() }).Where(item=>item.curve!=null&&item.curve.IsCircle())
                    .Select(item=>{
                        var circle=(double[])item.curve.CircleParams;
                        return new {item.edge,at=project(circle.Take(3).ToArray()),radius=circle[6]};
                    });
            }).ToArray();
            var centers=stations.OrderBy(x=>x).Select(x=>{
                var at=DrawingPoint(math,view,new[]{M(x),0,M(axisHeight)});
                return circles.Where(item=>Math.Abs(item.at[0]-at[0])<1e-5&&Math.Abs(item.at[1]-at[1])<1e-5)
                    .OrderByDescending(item=>item.radius).FirstOrDefault();
            }).ToArray();
            var bounds=(double[])view.GetOutline();
            for(int i=1;i<centers.Length;i++) {
                if(centers[i-1]==null||centers[i]==null)continue;
                AddVerifiedAssemblyDimension(doc,view,new DrawingVertex{entity=centers[i-1].edge,position=centers[i-1].at},
                    new DrawingVertex{entity=centers[i].edge,position=centers[i].at},
                    (centers[i-1].at[0]+centers[i].at[0])/2,bounds[1]-.008,true);
            }
            var baseComponent=VisibleAssemblyComponents(view).FirstOrDefault(c=>ModelPresentation.ModelId(c.GetPathName())=="housing");
            var center=centers.FirstOrDefault(c=>c!=null);
            if(baseComponent==null||center==null)return;
            var baseProject=AssemblyDrawingProjection(view,SourceComponent(sources,baseComponent));
            var foot=VisibleAssemblyEntities<Vertex>(view,baseComponent,swViewEntityType_e.swViewEntityType_Vertex)
                .Select(v=>new DrawingVertex{entity=v,position=baseProject((double[])v.GetPoint())})
                .OrderBy(p=>p.position[1]).FirstOrDefault();
            if(foot!=null)AddVerifiedAssemblyDimension(doc,view,foot,new DrawingVertex{entity=center.edge,position=center.at},
                bounds[0]-.008,(foot.position[1]+center.at[1])/2,false);
        }

        static void AddVerifiedAssemblyDimension(ModelDoc2 doc,View view,DrawingVertex first,DrawingVertex second,
            double x,double y,bool horizontal) {
            int axis=horizontal?0:1;
            double expected=Math.Abs(second.position[axis]-first.position[axis])/view.ScaleDecimal;
            if(expected<.0001)return;
            var dim=AddDrawingDimension(doc,view,first.entity,second.entity,x,y,horizontal);
            if(dim!=null&&Math.Abs(dim.GetDimension2(0).SystemValue-expected)>1e-5) {
                if(((Annotation)dim.GetAnnotation()).Select3(false,null))doc.Extension.DeleteSelection2(0);
                doc.ClearSelection2(true);
            }
        }

        static string InsertAssemblyItemNumbers(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,BomTableAnnotation bom,
            IList<View> views,IDictionary<string,Component2> sources,double width,double height) {
            var table=(TableAnnotation)bom;
            string bomName=bom.BomFeature.GetFeature().Name;
            double bomTop=((double[])table.GetAnnotation().GetPosition())[1]+
                Enumerable.Range(0,table.RowCount).Sum(row=>table.GetRowHeight(row));
            var itemsByInstance=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            var remaining=new HashSet<string>(StringComparer.Ordinal);
            var rowItems=new List<string>();
            var ordered=new List<Tuple<Note,string>>();
            for(int row=0;row<table.RowCount-1;row++) {
                string item=table.get_DisplayedText2(row,0,true);
                foreach(var component in (bom.GetComponents2(row,views[0].ReferencedConfiguration) as object[]??new object[0]).OfType<Component2>())
                    itemsByInstance[AssemblyInstanceKey(component)]=item;
                remaining.Add(item);
                rowItems.Add(item);
            }
            // The reference drawing reads the front, plan section, then side.
            var readingOrder=views.Take(1).Concat(views.Skip(2)).Concat(views.Skip(1).Take(1)).ToArray();
            var sideView=views[1];
            var placements=readingOrder.ToDictionary(view=>view,view=>new List<Tuple<Note,string,double[],int>>());
            foreach(var pass in new[]{true,false}) {
              foreach(var view in pass?new[]{sideView}:readingOrder) {
                doc.ClearSelection2(true);
                if(!drawing.ActivateView(view.GetName2()))continue;
                view.SetKeepLinkedToBOM(true,bomName);
                var outline=(double[])view.GetOutline();
                var items=placements[view];
                foreach(var component in VisibleAssemblyComponents(view).OrderBy(AssemblyInstanceKey,StringComparer.OrdinalIgnoreCase)) {
                    string id=ModelPresentation.ModelId(component.GetPathName());
                    if(pass&&id!="key_drive_outer"&&id!="key_driven_outer"&&id!="input_key_1"&&
                        id!="output_key_1"&&id!="output_key_2")continue;
                    string itemNumber;
                    if(!itemsByInstance.TryGetValue(AssemblyInstanceKey(component),out itemNumber)||!remaining.Contains(itemNumber))continue;
                    var source=SourceComponent(sources,component);
                    var edges=VisibleAssemblyEntities<Edge>(view,component,swViewEntityType_e.swViewEntityType_Edge);
                    var box=source.GetBox(false,false) as double[];
                    if(box==null||edges.Length==0)continue;
                    var project=AssemblyDrawingProjection(view,source);
                    var target=DrawingPoint(math,view,new[]{(box[0]+box[3])/2,(box[1]+box[4])/2,(box[2]+box[5])/2});
                    var candidates=edges.Take(80).Select(edge=>{
                        var data=edge.GetCurveParams3();
                        return new {edge,point=data==null?null:(double[])data.StartPoint};
                    }).Where(item=>item.point!=null)
                        .Select(item=>new {item.edge,at=project(item.point)})
                        .Where(item=>item.at[0]>=outline[0]&&item.at[0]<=outline[2]&&item.at[1]>=outline[1]&&item.at[1]<=outline[3])
                        .OrderBy(item=>Math.Abs(item.at[0]-target[0])+Math.Abs(item.at[1]-target[1]));
                    foreach(var candidate in candidates) {
                        doc.ClearSelection2(true);
                        if(!view.SelectEntity(candidate.edge,false))continue;
                        var options=doc.Extension.CreateBalloonOptions();
                        options.Style=(int)swBalloonStyle_e.swBS_Underline;
                        options.Size=(int)swBalloonFit_e.swBF_Tightest;
                        options.UpperTextContent=(int)swBalloonTextContent_e.swBalloonTextItemNumber;
                        var note=doc.Extension.InsertBOMBalloon2(options) as Note;
                        if(note==null)continue;
                        if(note.GetBomBalloonText(true)!=itemNumber) {
                            doc.ClearSelection2(true);
                            if(((Annotation)note.GetAnnotation()).Select3(false,null))doc.Extension.DeleteSelection2(0);
                            continue;
                        }
                        var annotation=(Annotation)note.GetAnnotation();
                        var leader=annotation.GetLeaderPointsAtIndex(0) as double[];
                        var arrow=leader!=null&&leader.Length>=6?leader.Skip(leader.Length-3).ToArray():candidate.at;
                        var attach=arrow[0]>=outline[0]&&arrow[0]<=outline[2]&&arrow[1]>=outline[1]&&arrow[1]<=outline[3]?
                            arrow:candidate.at;
                        int side;
                        var aim=AssemblyBalloonRay(outline,attach,view==views[1]&&outline[1]-.023<bomTop,out side);
                        items.Add(Tuple.Create(note,itemNumber,aim,side));
                        remaining.Remove(itemNumber);
                        break;
                    }
                }
              }
            }
            foreach(var view in readingOrder) {
                var outline=(double[])view.GetOutline();
                var items=placements[view];
                var notes=new List<Tuple<Note,string>>();
                var slots=new List<double[]>();
                double padding=.012;
                foreach(int side in new[]{0,2,1,3}) {
                    int coordinate=side<2?1:0;
                    var group=items.Where(item=>item.Item4==side)
                        .OrderBy(item=>item.Item3[coordinate]).ThenBy(item=>item.Item2,StringComparer.Ordinal).ToArray();
                    double low=Math.Max(.018,outline[coordinate]);
                    double high=Math.Min((coordinate==0?width:height)-.016,outline[coordinate+2]);
                    double gap=Math.Min(.007,(high-low)/Math.Max(1,group.Length-1));
                    var positions=new double[group.Length];
                    var sideSlots=new List<double[]>();
                    for(int i=0;i<group.Length;i++) {
                        double min=i==0?low:positions[i-1]+gap;
                        double max=high-gap*(group.Length-1-i);
                        double at=Math.Max(min,Math.Min(max,group[i].Item3[coordinate]));
                        positions[i]=at;
                        double x=side==0?outline[0]-padding:side==1?outline[2]+padding:at;
                        double y=side==2?outline[3]+padding+(view.Type==(int)swDrawingViewTypes_e.swDrawingSectionView?.009:0):
                            side==3?outline[1]-padding-.011:at;
                        sideSlots.Add(new[]{x,y});
                    }
                    bool reverse=side==1||side==3;
                    var clockwise=reverse?group.Reverse():group.AsEnumerable();
                    notes.AddRange(clockwise.Select(item=>Tuple.Create(item.Item1,item.Item2)));
                    slots.AddRange(reverse?sideSlots.AsEnumerable().Reverse():sideSlots);
                }
                PlaceAssemblyBalloons(notes,slots);
                ordered.AddRange(notes);
            }
            doc.ClearSelection2(true);
            var ranks=ordered.Select(item=>item.Item2).Concat(rowItems.Where(remaining.Contains))
                .Select((item,index)=>new {item,rank=index+1}).ToDictionary(entry=>entry.item,entry=>entry.rank);
            SortAssemblyBom(bom,table,rowItems,ranks);
            doc.EditRebuild3();
            if(ordered.Any(item=>item.Item1.GetBomBalloonText(true)!=ranks[item.Item2].ToString()))
                throw new Exception(PluginLanguage.Text("明细栏重排后，图中序号与明细栏不一致。","The BOM and drawing balloons disagree after renumbering."));
            return remaining.Count==0?"":PluginLanguage.Text("总装图有明细栏项目未能在视图中引出序号：",
                "Some BOM items could not be ballooned in the assembly views: ")+
                String.Join(", ",remaining.Select(item=>ranks[item]).OrderBy(rank=>rank));
        }

        static double[] AssemblyBalloonRay(double[] box,double[] attach,bool avoidBottom,out int side) {
            double x=(box[0]+box[2])/2,y=(box[1]+box[3])/2;
            double u=(attach[0]-x)/(box[2]-x),v=(attach[1]-y)/(box[3]-y);
            if(Math.Abs(u)>=Math.Abs(v)||(avoidBottom&&v<0)) {
                side=u<0?0:1;
                y+=Math.Max(-1,Math.Min(1,v/Math.Max(.001,Math.Abs(u))))*(box[3]-y);
            } else {
                side=v<0?3:2;
                x+=Math.Max(-1,Math.Min(1,u/Math.Max(.001,Math.Abs(v))))*(box[2]-x);
            }
            return new[]{x,y};
        }

        static void SortAssemblyBom(BomTableAnnotation bom,TableAnnotation table,IList<string> rowItems,
            IDictionary<string,int> ranks) {
            int column=table.ColumnCount;
            double rowHeight=table.GetRowHeight(0);
            double[] widths=Enumerable.Range(0,column).Select(table.GetColumnWidth).ToArray();
            if(!table.InsertColumn2((int)swTableItemInsertPosition_e.swTableItemInsertPosition_Last,0,"",0))
                throw new Exception(PluginLanguage.Text("无法建立明细栏排序列。","Could not add a BOM sort column."));
            try {
                for(int row=0;row<rowItems.Count;row++)table.set_Text2(row,column,true,ranks[rowItems[row]].ToString("D6"));
                var sort=bom.GetBomTableSortData();
                sort.ItemGroups=null;
                sort.DoNotChangeItemNumber=false;
                sort.SaveCurrentSortParameters=false;
                for(int index=0;index<3;index++) {
                    sort.set_ColumnIndex(index,index==0?column:-1);
                    sort.set_Ascending(index,true);
                }
                if(!bom.Sort(sort))throw new Exception(PluginLanguage.Text("无法按视图顺序重排明细栏。","Could not sort the BOM in drawing order."));
            } finally {table.DeleteColumn(column);}
            for(int i=0;i<widths.Length;i++)table.SetColumnWidth(i,widths[i],0);
            FormatDrawingTable(table,Math.Min(.0024,rowHeight-.001),rowHeight);
        }

        static void PlaceAssemblyBalloons(IList<Tuple<Note,string>> notes,IList<double[]> slots) {
            var leaders=new double[notes.Count][];
            for(int i=0;i<notes.Count;i++) {
                var annotation=(Annotation)notes[i].Item1.GetAnnotation();
                annotation.SetPosition2(slots[i][0],slots[i][1],0);
                leaders[i]=annotation.GetLeaderPointsAtIndex(0) as double[];
            }
            // Swapping labels between fixed locations preserves the clockwise sequence.
            // Accept a swap only when it removes more crossings than it adds.
            for(int pass=0;pass<notes.Count;pass++) {
                bool improved=false;
                for(int a=0;a<notes.Count;a++) {
                    for(int b=a+1;b<notes.Count;b++) {
                        if(leaders[a]==null||leaders[b]==null)continue;
                        int oldScore=BalloonSwapCrossings(leaders,a,b);
                        if(oldScore==0)continue;
                        var noteA=(Annotation)notes[a].Item1.GetAnnotation();
                        var noteB=(Annotation)notes[b].Item1.GetAnnotation();
                        noteA.SetPosition2(slots[b][0],slots[b][1],0);
                        noteB.SetPosition2(slots[a][0],slots[a][1],0);
                        var previousA=leaders[a]; var previousB=leaders[b];
                        leaders[a]=noteB.GetLeaderPointsAtIndex(0) as double[];
                        leaders[b]=noteA.GetLeaderPointsAtIndex(0) as double[];
                        if(leaders[a]!=null&&leaders[b]!=null&&BalloonSwapCrossings(leaders,a,b)<oldScore) {
                            var swap=notes[a]; notes[a]=notes[b]; notes[b]=swap;
                            improved=true;
                        } else {
                            noteA.SetPosition2(slots[a][0],slots[a][1],0);
                            noteB.SetPosition2(slots[b][0],slots[b][1],0);
                            leaders[a]=previousA; leaders[b]=previousB;
                        }
                    }
                }
                if(!improved)break;
            }
        }

        static int BalloonSwapCrossings(double[][] leaders,int a,int b) {
            int count=BalloonLeadersCross(leaders[a],leaders[b])?1:0;
            for(int i=0;i<leaders.Length;i++) {
                if(i==a||i==b)continue;
                if(BalloonLeadersCross(leaders[i],leaders[a]))count++;
                if(BalloonLeadersCross(leaders[i],leaders[b]))count++;
            }
            return count;
        }

        static bool BalloonLeadersCross(double[] a,double[] b) {
            if(a==null||b==null||a.Length<6||b.Length<6)return false;
            return BalloonSide(a,b,0)*BalloonSide(a,b,3)<-1e-17&&BalloonSide(b,a,0)*BalloonSide(b,a,3)<-1e-17;
        }

        static double BalloonSide(double[] line,double[] point,int index) {
            return (line[3]-line[0])*(point[index+1]-line[1])-(line[4]-line[1])*(point[index]-line[0]);
        }

        sealed class AssemblyGearDrawing {
            public string modelId;
            public double station, width, root, pitch, tip;
        }

        static AssemblyGearDrawing GearDrawingGeometry(string id,double station,double width,double module,int teeth,double helix) {
            double pitch=module*teeth/Math.Cos(helix*Math.PI/180);
            return new AssemblyGearDrawing{modelId=id,station=M(station),width=M(width),
                root=M(GearRootDiameter(module,teeth,helix)/2),pitch=M(pitch/2),tip=M(pitch/2+module)};
        }

        static AssemblyGearDrawing IntegralGearDrawing(string id,GearShaftSection[] sections,double module,int teeth,double helix) {
            double station=0;
            foreach(var section in sections) {
                if(section.kind=="gear")return GearDrawingGeometry(id,station,section.length,module,teeth,helix);
                station+=section.length;
            }
            return null;
        }

        static void DrawAssemblyGearMeshes(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,
            Parameters parameters,IDictionary<string,Component2> sources) {
            var meshes=new List<AssemblyGearDrawing[]>();
            if(parameters.schema_version==5) {
                var spec=parameters.two_stage;
                var high=spec.high_pair; var low=spec.low_pair;
                meshes.Add(new[]{IntegralGearDrawing("input_shaft",TShaft(spec,"input").sections,high.module,high.pinion_teeth,high.helix_angle),
                    GearDrawingGeometry("high_wheel",0,high.wheel_width,high.module,high.wheel_teeth,high.helix_angle)});
                meshes.Add(new[]{GearDrawingGeometry("low_pinion",0,low.pinion_width,low.module,low.pinion_teeth,low.helix_angle),
                    GearDrawingGeometry("low_wheel",0,low.wheel_width,low.module,low.wheel_teeth,low.helix_angle)});
            } else if(parameters.gears!=null) {
                var gear=parameters.gears;
                meshes.Add(new[]{IntegralGearDrawing("drive_gear_shaft",gear.high_sections,gear.module,gear.pinion_teeth,gear.helix_angle),
                    GearDrawingGeometry("driven_gear",0,gear.driven_width,gear.module,gear.driven_teeth,gear.helix_angle)});
            }
            if(meshes.Count==0)return;
            doc.ClearSelection2(true);
            if(!drawing.ActivateView(view.GetName2()))return;
            const string outline="ReducerGearOutlines",pitch="ReducerGearPitch",hidden="ReducerGearHiddenTips";
            drawing.CreateLayer2(outline,PluginLanguage.Text("齿顶和齿根实线","Solid gear outlines"),0,
                (int)swLineStyles_e.swLineCONTINUOUS,(int)swLineWeights_e.swLW_NORMAL,true,true);
            drawing.CreateLayer2(pitch,PluginLanguage.Text("齿轮分度线","Gear pitch lines"),0,
                (int)swLineStyles_e.swLineCENTER,(int)swLineWeights_e.swLW_THIN,true,true);
            drawing.CreateLayer2(hidden,PluginLanguage.Text("啮合区被遮挡齿顶","Hidden tips in mesh"),0,
                (int)swLineStyles_e.swLineHIDDEN,(int)swLineWeights_e.swLW_THIN,true,true);
            var components=VisibleAssemblyComponents(view);
            var transform=((Sketch)view.GetSketch()).ModelToSketchTransform;
            foreach(var mesh in meshes) {
                if(mesh.Any(gear=>gear==null))continue;
                var projected=mesh.Select(gear=>{
                    var component=components.FirstOrDefault(c=>ModelPresentation.ModelId(c.GetPathName())==gear.modelId);
                    if(component==null)return null;
                    var project=AssemblyDrawingProjection(view,SourceComponent(sources,component));
                    return Tuple.Create(component,project(new[]{gear.station,0.0,0.0}),project(new[]{gear.station+gear.width,0.0,0.0}));
                }).ToArray();
                if(projected.Any(gear=>gear==null))continue;
                for(int i=0;i<mesh.Length;i++) {
                    var gear=mesh[i]; var projectedGear=projected[i]; var mate=projected[1-i];
                    HideProjectedGearTeeth(doc,drawing,view,projectedGear.Item1,gear);
                    double center=projectedGear.Item2[0], toward=Math.Sign(mate.Item2[0]-center);
                    if(toward==0)continue;
                    double bottom=Math.Min(projectedGear.Item2[1],projectedGear.Item3[1]);
                    double top=Math.Max(projectedGear.Item2[1],projectedGear.Item3[1]);
                    double overlapLow=Math.Max(bottom,Math.Min(mate.Item2[1],mate.Item3[1]));
                    double overlapHigh=Math.Min(top,Math.Max(mate.Item2[1],mate.Item3[1]));
                    double scale=view.ScaleDecimal;
                    foreach(double side in new[]{-toward,toward}) {
                        double tipX=center+side*gear.tip*scale, rootX=center+side*gear.root*scale;
                        double pitchX=center+side*gear.pitch*scale;
                        bool masked=i==1&&side==toward&&overlapHigh>overlapLow;
                        if(masked) {
                            DrawGearLine(doc,math,transform,tipX,bottom,tipX,overlapLow,outline,swLineStyles_e.swLineCONTINUOUS);
                            DrawGearLine(doc,math,transform,tipX,overlapLow,tipX,overlapHigh,hidden,swLineStyles_e.swLineHIDDEN);
                            DrawGearLine(doc,math,transform,tipX,overlapHigh,tipX,top,outline,swLineStyles_e.swLineCONTINUOUS);
                        } else DrawGearLine(doc,math,transform,tipX,bottom,tipX,top,outline,swLineStyles_e.swLineCONTINUOUS);
                        DrawGearLine(doc,math,transform,rootX,bottom,rootX,top,outline,swLineStyles_e.swLineCONTINUOUS);
                        DrawGearLine(doc,math,transform,rootX,bottom,tipX,bottom,outline,swLineStyles_e.swLineCONTINUOUS);
                        DrawGearLine(doc,math,transform,rootX,top,tipX,top,outline,swLineStyles_e.swLineCONTINUOUS);
                        double matePitch=mate.Item2[0]-side*mesh[1-i].pitch*scale;
                        if(masked&&Math.Abs(matePitch-pitchX)<.00015) {
                            DrawGearLine(doc,math,transform,pitchX,bottom,pitchX,overlapLow,pitch,swLineStyles_e.swLineCENTER);
                            DrawGearLine(doc,math,transform,pitchX,overlapHigh,pitchX,top,pitch,swLineStyles_e.swLineCENTER);
                        } else DrawGearLine(doc,math,transform,pitchX,bottom,pitchX,top,pitch,swLineStyles_e.swLineCENTER);
                    }
                }
            }
            doc.ClearSelection2(true);
            doc.EditRebuild3();
        }

        static void HideProjectedGearTeeth(ModelDoc2 doc,DrawingDoc drawing,View view,Component2 component,AssemblyGearDrawing gear) {
            const double tolerance=.00015;
            Func<double[],bool> isTooth=point=>point[0]>=gear.station-tolerance&&point[0]<=gear.station+gear.width+tolerance&&
                point[1]*point[1]+point[2]*point[2]>=(gear.root-tolerance)*(gear.root-tolerance);
            var teeth=new List<DispatchWrapper>();
            foreach(var edge in VisibleAssemblyEntities<Edge>(view,component,swViewEntityType_e.swViewEntityType_Edge)) {
                var curve=edge.GetCurveParams3();
                if(curve==null||!isTooth((double[])curve.StartPoint)||!isTooth((double[])curve.EndPoint))continue;
                teeth.Add(new DispatchWrapper(edge));
            }
            if(teeth.Count==0)return;
            doc.ClearSelection2(true);
            var selection=((SelectionMgr)doc.SelectionManager).CreateSelectData();
            selection.View=view;
            if(doc.Extension.MultiSelect2(teeth.ToArray(),false,selection)>0)drawing.HideEdge();
            doc.ClearSelection2(true);
        }

        static void DrawGearLine(ModelDoc2 doc,MathUtility math,MathTransform transform,double x1,double y1,double x2,double y2,
            string layer,swLineStyles_e style) {
            if(Math.Abs(x1-x2)+Math.Abs(y1-y2)<.000001)return;
            var a=DrawingSketchPoint(math,transform,x1,y1); var b=DrawingSketchPoint(math,transform,x2,y2);
            var line=doc.SketchManager.CreateLine(a[0],a[1],0,b[0],b[1],0);
            if(line==null)return;
            line.Layer=layer;
            line.Style=(int)style;
        }

        static double[] DrawingPoint(MathUtility math,View view,double[] modelPoint) {
            var point=(MathPoint)math.CreatePoint(modelPoint);
            return (double[])((MathPoint)point.MultiplyTransform(view.ModelToViewTransform)).ArrayData;
        }

        static double[] DrawingSketchPoint(MathUtility math,MathTransform sheetToSketch,double x,double y) {
            var point=(MathPoint)math.CreatePoint(new[]{x,y,0.0});
            return (double[])((MathPoint)point.MultiplyTransform(sheetToSketch)).ArrayData;
        }

        static View CreateDrawingSection(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View parent,double[] modelPoint,
            int cutAxis,double x,double y,string label,swCreateSectionViewAtOptions_e options,Component2[] uncut=null) {
            var cut=DrawingPoint(math,parent,modelPoint);
            var box=(double[])parent.GetOutline();
            var end=(double[])cut.Clone();
            cut[cutAxis]=box[cutAxis]-.005;
            end[cutAxis]=box[cutAxis+2]+.005;
            var transform=((Sketch)parent.GetSketch()).ModelToSketchTransform;
            var start=DrawingSketchPoint(math,transform,cut[0],cut[1]);
            end=DrawingSketchPoint(math,transform,end[0],end[1]);
            doc.ClearSelection2(true);
            if(!drawing.ActivateView(parent.GetName2()))throw new Exception(PluginLanguage.Text("无法进入剖切母视图。","Could not activate the parent view for sectioning."));
            var sketchManager=doc.SketchManager;
            bool addToDatabase=sketchManager.AddToDB;
            SketchSegment line;
            try {
                // Keep the cutting line on the calculated section plane even when sketch inferencing is enabled.
                sketchManager.AddToDB=true;
                line=sketchManager.CreateLine(start[0],start[1],0,end[0],end[1],0);
            } finally {sketchManager.AddToDB=addToDatabase;}
            doc.ClearSelection2(true);
            if(line==null||!line.Select4(false,null))throw new Exception(PluginLanguage.Text("无法建立剖切线 ","Could not create cutting line ")+label+"。");
            var section=drawing.CreateSectionViewAt4(x,y,0,label,(int)options,null);
            doc.ClearSelection2(true);
            if(section!=null&&uncut!=null&&uncut.Length>0) {
                var definition=(DrSection)section.GetSection();
                if(definition==null||!definition.SetExcludedComponents(uncut.Select(component=>new DispatchWrapper(component)).ToArray()))
                    throw new Exception(PluginLanguage.Text("总装剖视未能排除沿轴向剖切的轴、平键和紧固件。","Could not leave shafts, keys and fasteners unsectioned in the assembly view."));
            }
            doc.EditRebuild3();
            if(section!=null&&section.GetFaceHatchCount()==0)doc.ForceRebuild3(false);
            if(section==null||section.Type!=(int)swDrawingViewTypes_e.swDrawingSectionView||section.GetFaceHatchCount()==0)
                throw new Exception(PluginLanguage.Text("剖切 ","Section ")+label+PluginLanguage.Text(" 未生成实体断面。请核对模型与参数是否属于同一批次。"," produced no solid cross-section. Verify that the model and parameters are from the same run."));
            section.SetName2(PluginLanguage.Text("剖视图 ","Section ")+label+"-"+label);
            return section;
        }

        sealed class DrawingVertex {
            public object entity;
            public double[] position;
        }

        static DrawingVertex[] DrawingVertices(View view) {
            return ((object[])view.GetVisibleEntities2(null,(int)swViewEntityType_e.swViewEntityType_Vertex)??new object[0])
                .Cast<Vertex>().Select(vertex=>new DrawingVertex{entity=vertex,position=(double[])vertex.GetPoint()}).ToArray();
        }

        static DisplayDimension AddDrawingDimension(ModelDoc2 doc,View view,object first,object second,double x,double y,bool horizontal) {
            doc.ClearSelection2(true);
            DisplayDimension dimension=null;
            if(view.SelectEntity(first,false)&&view.SelectEntity(second,true)) {
                dimension=(horizontal?doc.AddHorizontalDimension2(x,y,0):doc.AddVerticalDimension2(x,y,0)) as DisplayDimension;
            }
            doc.ClearSelection2(true);
            return dimension;
        }

        static void AddGearBoreDimension(ModelDoc2 doc,View view,double diameter,bool below) {
            var edges=(object[])view.GetVisibleEntities2(null,(int)swViewEntityType_e.swViewEntityType_Edge)??new object[0];
            foreach(Edge edge in edges) {
                var curve=edge.IGetCurve();
                if(curve==null||!curve.IsCircle()||Math.Abs(((double[])curve.CircleParams)[6]-diameter/2)>1e-6)continue;
                var bounds=(double[])view.GetOutline();
                doc.ClearSelection2(true);
                if(view.SelectEntity(edge,false))
                    doc.AddDiameterDimension2(bounds[2]+.008,below?bounds[1]+.007:bounds[3]-.010,0);
                doc.ClearSelection2(true);
                break;
            }
        }

        static void DrawOilIndicatorViews(SldWorks app,ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View face,
            AuxiliarySpec spec,double width,double height) {
            var center=DrawingPoint(math,face,new double[3]);
            double radius=M(spec.outer_diameter/2)*face.ScaleDecimal;
            double reach=radius+.012;
            double diagonal=reach/Math.Sqrt(2);
            var transform=((Sketch)face.GetSketch()).ModelToSketchTransform;
            var top=DrawingSketchPoint(math,transform,center[0],center[1]+reach);
            var turn=DrawingSketchPoint(math,transform,center[0],center[1]);
            var end=DrawingSketchPoint(math,transform,center[0]+diagonal,center[1]-diagonal);
            doc.ClearSelection2(true);
            if(!drawing.ActivateView(face.GetName2()))throw new Exception(PluginLanguage.Text("无法激活油位指示片端面视图。","Could not activate the oil level indicator face view."));
            var manager=doc.SketchManager;
            bool addToDatabase=manager.AddToDB;
            SketchSegment first,second;
            try {
                manager.AddToDB=true;
                first=manager.CreateLine(top[0],top[1],0,turn[0],turn[1],0);
                second=manager.CreateLine(turn[0],turn[1],0,end[0],end[1],0);
            } finally {manager.AddToDB=addToDatabase;}
            doc.ClearSelection2(true);
            if(first==null||second==null||!first.Select4(false,null)||!second.Select4(true,null))
                throw new Exception(PluginLanguage.Text("无法建立油位指示片的旋转剖切线。","Could not create the aligned cutting line for the oil level indicator."));
            var section=drawing.CreateSectionViewAt4(width*.69,height*.61,0,"A",
                (int)(swCreateSectionViewAtOptions_e.swCreateSectionView_OffsetSection|
                      swCreateSectionViewAtOptions_e.swCreateSectionView_NotAligned|
                      swCreateSectionViewAtOptions_e.swCreateSectionView_ChangeDirection),null);
            doc.ClearSelection2(true);
            doc.ForceRebuild3(false);
            if(section==null||section.Type!=(int)swDrawingViewTypes_e.swDrawingSectionView||section.GetFaceHatchCount()==0)
                throw new Exception(PluginLanguage.Text("未能生成油位指示片的 A–A 旋转剖视。","Could not generate the A–A aligned section of the oil level indicator."));
            section.SetName2(PluginLanguage.Text("旋转剖视图 A–A","Aligned section A–A"));

            var layers=(LayerMgr)doc.GetLayerManager();
            string activeLayer=layers.GetCurrentLayer();
            const string points="ReducerIndicatorDimensionPoints",axes="ReducerIndicatorAxes";
            drawing.CreateLayer2(points,PluginLanguage.Text("油位指示片尺寸定位点","Indicator dimension points"),0,
                (int)swLineStyles_e.swLineCONTINUOUS,(int)swLineWeights_e.swLW_THIN,true,false);
            drawing.CreateLayer2(axes,PluginLanguage.Text("油位指示片中心线","Indicator centerlines"),0,
                (int)swLineStyles_e.swLineCENTER,(int)swLineWeights_e.swLW_THIN,true,true);
            layers.SetCurrentLayer(activeLayer);
            int input=(int)swUserPreferenceToggle_e.swInputDimValOnCreate;
            bool prompt=app.GetUserPreferenceToggle(input);
            try {
                if(prompt)app.SetUserPreferenceToggle(input,false);
                DimensionIndicatorScallop(doc,drawing,math,face,spec,center,radius);
                DimensionIndicatorSection(doc,drawing,math,section,spec,points);
            } finally {
                if(prompt)app.SetUserPreferenceToggle(input,true);
                var layer=layers.IGetLayer(points);
                if(layer!=null)layer.Visible=false;
            }
            AddAssemblyCenterline(doc,drawing,math,face,axes,center[0]-radius-.006,center[1],center[0]+radius+.006,center[1]);
            AddAssemblyCenterline(doc,drawing,math,face,axes,center[0],center[1]-radius-.006,center[0],center[1]+radius+.006);
            var sectionCenter=DrawingPoint(math,section,new double[3]);
            var back=DrawingPoint(math,section,new[]{M(spec.height),0.0,0.0});
            AddAssemblyCenterline(doc,drawing,math,section,axes,Math.Min(sectionCenter[0],back[0])-.006,sectionCenter[1],
                Math.Max(sectionCenter[0],back[0])+.006,sectionCenter[1]);
        }

        static void DrawOilCoverViews(SldWorks app,ModelDoc2 doc,DrawingDoc drawing,MathUtility math,ModelDoc2 source,
            View side,View end,AuxiliarySpec spec) {
            CreateOilCoverHalfSection(doc,drawing,math,side,spec);
            var layers=(LayerMgr)doc.GetLayerManager();
            string activeLayer=layers.GetCurrentLayer();
            const string points="ReducerOilCoverDimensionGeometry", axes="ReducerOilCoverAxes";
            drawing.CreateLayer2(points,PluginLanguage.Text("油标盖尺寸定位几何","Oil cover dimension geometry"),0,
                (int)swLineStyles_e.swLineCONTINUOUS,(int)swLineWeights_e.swLW_THIN,true,false);
            drawing.CreateLayer2(axes,PluginLanguage.Text("油标盖中心线","Oil cover centerlines"),0,
                (int)swLineStyles_e.swLineCENTER,(int)swLineWeights_e.swLW_THIN,true,true);
            layers.SetCurrentLayer(activeLayer);
            int input=(int)swUserPreferenceToggle_e.swInputDimValOnCreate;
            bool prompt=app.GetUserPreferenceToggle(input);
            try {
                if(prompt)app.SetUserPreferenceToggle(input,false);
                DimensionOilCoverSide(doc,drawing,math,source,side,spec,points);
                DimensionOilCoverEnd(doc,drawing,math,end,spec,points);
            } finally {
                if(prompt)app.SetUserPreferenceToggle(input,true);
                var layer=layers.IGetLayer(points);
                if(layer!=null)layer.Visible=false;
            }
            var a=DrawingPoint(math,side,new double[3]);
            var b=DrawingPoint(math,side,new[]{M(spec.right_vertical_x),0.0,0.0});
            AddAssemblyCenterline(doc,drawing,math,side,axes,a[0]-.007,a[1],b[0]+.007,a[1]);
            var center=DrawingPoint(math,end,new double[3]);
            double span=M(spec.outer_arc_height)*end.ScaleDecimal+.007;
            AddAssemblyCenterline(doc,drawing,math,end,axes,center[0]-span,center[1],center[0]+span,center[1]);
            AddAssemblyCenterline(doc,drawing,math,end,axes,center[0],center[1]-span,center[0],center[1]+span);
        }

        static void CreateOilCoverHalfSection(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,AuxiliarySpec spec) {
            var box=(double[])view.GetOutline();
            double axis=DrawingPoint(math,view,new double[3])[1];
            var transform=((Sketch)view.GetSketch()).ModelToSketchTransform;
            var corners=new[]{
                DrawingSketchPoint(math,transform,box[0]-.008,axis),
                DrawingSketchPoint(math,transform,box[2]+.008,axis),
                DrawingSketchPoint(math,transform,box[2]+.008,box[1]-.008),
                DrawingSketchPoint(math,transform,box[0]-.008,box[1]-.008)
            };
            doc.ClearSelection2(true);
            if(!drawing.ActivateView(view.GetName2()))throw new Exception(PluginLanguage.Text("无法激活油标盖主视图。","Could not activate the oil cover side view."));
            var sketch=doc.SketchManager;
            bool addToDatabase=sketch.AddToDB;
            var profile=new SketchSegment[corners.Length];
            try {
                sketch.AddToDB=true;
                for(int i=0;i<corners.Length;i++) {
                    var a=corners[i]; var b=corners[(i+1)%corners.Length];
                    profile[i]=sketch.CreateLine(a[0],a[1],0,b[0],b[1],0);
                }
            } finally {sketch.AddToDB=addToDatabase;}
            doc.ClearSelection2(true);
            if(profile.Any(line=>line==null))throw new Exception(PluginLanguage.Text("无法建立油标盖半剖轮廓。","Could not create the half-section profile."));
            foreach(var line in profile)line.Select4(true,null);
            if(!drawing.CreateBreakOutSection(M(spec.outer_arc_height)))
                throw new Exception(PluginLanguage.Text("无法创建油标盖半剖视图。","Could not create the oil cover half section."));
            doc.ClearSelection2(true);
            doc.ForceRebuild3(false);
            if(view.GetFaceHatchCount()==0)
                throw new Exception(PluginLanguage.Text("油标盖半剖未生成剖面线。","The oil cover half section has no hatch."));
        }

        static void DimensionOilCoverSide(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,ModelDoc2 source,View view,
            AuxiliarySpec part,string layer) {
            Func<double,double,double[]> at=(x,y)=>DrawingPoint(math,view,new[]{M(x),M(y),0.0});
            double length=part.right_vertical_x, shoulder=length-part.upper_step_length, step=length-part.lower_return_length;
            double outside=part.outer_arc_height, major=outside-part.drop_1, counterbore=major-part.drop_2;
            double hexEnd=part.outer_arc_radius-part.inner_arc_radius+part.hex_offset;
            var zero=at(0,0); var back=at(length,0);
            double top=at(0,outside)[1]+.010,bottom=at(0,-outside)[1]-.012;
            AddOilCoverDimension(doc,drawing,math,view,at(0,0),at(length,-major),(zero[0]+back[0])/2,bottom,true,layer);
            AddOilCoverDimension(doc,drawing,math,view,at(shoulder,outside),at(length,major),
                (at(shoulder,0)[0]+back[0])/2,top,true,layer);
            AddOilCoverDimension(doc,drawing,math,view,at(hexEnd,outside),at(shoulder,outside),
                (at(hexEnd,0)[0]+at(shoulder,0)[0])/2,top,true,layer);
            AddOilCoverDimension(doc,drawing,math,view,at(step,-part.inner_arc_height),at(length,-counterbore),
                (at(step,0)[0]+back[0])/2,zero[1]-.014,true,layer);
            AddOilCoverDimension(doc,drawing,math,view,at(step,-part.inner_arc_height),at(step,part.inner_arc_height),
                back[0]+.012,zero[1],false,layer,"<MOD-DIAM>");
            AddOilCoverDimension(doc,drawing,math,view,at(length,-counterbore),at(length,counterbore),
                back[0]+.025,zero[1],false,layer,"<MOD-DIAM>");
            var thread=AddOilCoverDimension(doc,drawing,math,view,at(length,-major),at(length,major),
                back[0]+.038,zero[1],false,layer,"<MOD-DIAM>");
            var callout=CosmeticThreadCallout((Feature)source.FirstFeature(),false);
            if(!String.IsNullOrWhiteSpace(callout)) {
                thread.ShowDimensionValue=false;
                thread.SetText((int)swDimensionTextParts_e.swDimensionTextPrefix,callout);
            }
            AddOilCoverSphereRadius(doc,drawing,math,view,at,part.outer_arc_radius,part.outer_arc_radius,outside,layer,true);
            AddOilCoverSphereRadius(doc,drawing,math,view,at,part.outer_arc_radius,part.inner_arc_radius,part.inner_arc_height,layer,false);
        }

        static string CosmeticThreadCallout(Feature feature,bool subfeature) {
            for(var item=feature;item!=null;item=(Feature)(subfeature?item.GetNextSubFeature():item.GetNextFeature())) {
                if(item.GetTypeName2()=="CosmeticThread") {
                    var data=item.GetDefinition() as CosmeticThreadFeatureData;
                    if(data!=null&&!String.IsNullOrWhiteSpace(data.ThreadCallout))return data.ThreadCallout;
                }
                var callout=CosmeticThreadCallout((Feature)item.GetFirstSubFeature(),true);
                if(callout!=null)return callout;
            }
            return null;
        }

        const string VentDimensionLayer="ReducerVentDimensionPoints";
        const string VentAxisLayer="ReducerVentCenterlines";

        static void DrawVentPlugView(SldWorks app,ModelDoc2 doc,DrawingDoc drawing,MathUtility math,ModelDoc2 source,View view,AuxiliarySpec vent) {
            var stations=vent.section.Zip(vent.section.Skip(1),(a,b)=>new[]{a,b})
                .Where(edge=>edge[0][1]>0&&Math.Abs(edge[0][1]-edge[1][1])<1e-7&&edge[1][0]>edge[0][0]).ToArray();
            if(stations.Length<3)throw new Exception(PluginLanguage.Text("通气塞轮廓缺少可标注的台阶。","The vent plug profile is missing dimensionable steps."));
            var thread=stations[0];
            var relief=stations[1];
            var neck=stations.FirstOrDefault(edge=>vent.side_hole_x>=edge[0][0]&&vent.side_hole_x<=edge[1][0])??stations[2];
            double length=vent.section.Max(point=>point[0]),bottom=vent.section.Min(point=>point[0]);
            double outer=vent.section.Max(point=>point[1]),outerStation=vent.section.First(point=>point[1]==outer)[0];
            double bore=vent.axial_hole_profile.Max(point=>point[1]);
            double boreStart=vent.axial_hole_profile.Where(point=>point[1]==bore).Min(point=>point[0]);
            double boreDepth=vent.axial_hole_profile.Where(point=>point[1]==bore).Max(point=>point[0]);
            double boreTip=vent.axial_hole_profile.Max(point=>point[0]);
            // The hole is drilled from local -Z, which projects to the right after rotating the bottom view.
            Func<double,double,double[]> at=(axial,radial)=>DrawingPoint(math,view,new[]{M(axial),0.0,M(-radial)});
            var limits=(double[])view.GetOutline();
            CreateVentPlugBreakout(doc,drawing,math,view,at,bottom,length,boreTip,neck[1][0],outer);
            var layers=(LayerMgr)doc.GetLayerManager();
            var active=layers.GetCurrentLayer();
            drawing.CreateLayer2(VentDimensionLayer,PluginLanguage.Text("通气塞尺寸定位点","Vent plug dimension points"),0,
                (int)swLineStyles_e.swLineCONTINUOUS,(int)swLineWeights_e.swLW_THIN,true,false);
            drawing.CreateLayer2(VentAxisLayer,PluginLanguage.Text("通气塞中心线","Vent plug centerlines"),0,
                (int)swLineStyles_e.swLineCENTER,(int)swLineWeights_e.swLW_THIN,true,true);
            layers.SetCurrentLayer(active);
            int input=(int)swUserPreferenceToggle_e.swInputDimValOnCreate;
            bool prompt=app.GetUserPreferenceToggle(input);
            try {
                if(prompt)app.SetUserPreferenceToggle(input,false);
                string diameter="<MOD-DIAM>";
                var origin=at(bottom,0);var top=at(length,0);
                var callout=CosmeticThreadCallout((Feature)source.FirstFeature(),false);
                AddVentDimension(doc,drawing,math,view,at(outerStation,-outer),at(outerStation,outer),true,top[1]+.024,diameter);
                AddVentDimension(doc,drawing,math,view,at(neck[1][0],-neck[0][1]),at(neck[1][0],neck[0][1]),true,top[1]+.014,diameter);
                AddVentDimension(doc,drawing,math,view,at(boreStart,-bore),at(boreStart,bore),true,origin[1]-.012,diameter);
                var shank=AddVentDimension(doc,drawing,math,view,at(thread[0][0],-thread[0][1]),at(thread[0][0],thread[0][1]),
                    true,origin[1]-.023,String.IsNullOrWhiteSpace(callout)?diameter:callout);
                if(!String.IsNullOrWhiteSpace(callout))shank.ShowDimensionValue=false;
                AddVentDimension(doc,drawing,math,view,origin,at(neck[1][0],-neck[0][1]),false,limits[0]-.017);
                AddVentDimension(doc,drawing,math,view,origin,at(neck[0][0],-neck[0][1]),false,limits[0]-.008);
                AddVentDimension(doc,drawing,math,view,at(relief[0][0],-relief[0][1]),at(relief[1][0],-relief[1][1]),
                    false,at(0,-neck[0][1])[0]-.004);
                AddVentDimension(doc,drawing,math,view,at(boreStart,-bore),at(boreDepth,-bore),false,origin[0]-.0025);
                var radial=at(vent.side_hole_x,neck[0][1]);
                AddVentDimension(doc,drawing,math,view,radial,top,false,limits[2]+.010);
                AddVentDimension(doc,drawing,math,view,origin,top,false,limits[2]+.021);
                double halfHole=vent.side_hole_diameter/2;
                AddVentDimension(doc,drawing,math,view,at(vent.side_hole_x-halfHole,neck[0][1]),at(vent.side_hole_x+halfHole,neck[0][1]),
                    false,limits[2]-.001,diameter);
                AddAssemblyCenterline(doc,drawing,math,view,VentAxisLayer,origin[0],origin[1]-.004,top[0],top[1]+.005);
                AddAssemblyCenterline(doc,drawing,math,view,VentAxisLayer,origin[0]-.003,radial[1],radial[0]+.005,radial[1]);
                foreach(var edge in vent.section.Zip(vent.section.Skip(1),(a,b)=>new[]{a,b})) {
                    double size=edge[1][0]-edge[0][0];
                    if(edge[0][1]<=0||edge[1][1]<=0||size<1e-7||Math.Abs(Math.Abs(edge[1][1]-edge[0][1])-size)>1e-7)continue;
                    bool lower=edge[0][0]<=bottom+1e-7;
                    var target=at((edge[0][0]+edge[1][0])/2,(edge[0][1]+edge[1][1])/2*(lower?1:-1));
                    double x=lower?target[0]+.018:limits[0]-.010;
                    AddVentChamferCallout(doc,drawing,math,view,target,x,target[1]+(lower?-.006:.008),size);
                }
            } finally {
                if(prompt)app.SetUserPreferenceToggle(input,true);
                layers.IGetLayer(VentDimensionLayer).Visible=false;
            }
        }

        static void CreateVentPlugBreakout(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,
            Func<double,double,double[]> at,double bottom,double top,double boreTip,double shoulder,double radius) {
            double edge=Math.Min(shoulder,top-(top-bottom)*.12);
            double crest=Math.Min(top-(top-bottom)*.06,Math.Max(edge+(top-bottom)*.07,boreTip+(top-bottom)*.045));
            double margin=radius*1.5;
            var contour=new[]{at(edge-.5,-margin),at(edge,-radius),at(edge+.5,-radius*.54),at(crest,0),
                at(edge+.7,radius*.63),at(edge,radius),at(edge-.5,margin),
                at(bottom-margin,margin),at(bottom-margin,-margin),at(edge-.5,-margin)};
            var transform=((Sketch)view.GetSketch()).ModelToSketchTransform;
            var coordinates=contour.SelectMany(point=>DrawingSketchPoint(math,transform,point[0],point[1]).Take(2).Concat(new[]{0.0})).ToArray();
            doc.ClearSelection2(true);
            if(!drawing.ActivateView(view.GetName2()))throw new Exception(PluginLanguage.Text("无法激活通气塞主视图。","Could not activate the vent plug front view."));
            var sketch=doc.SketchManager;
            bool addToDatabase=sketch.AddToDB;
            SketchSegment profile;
            try {
                sketch.AddToDB=true;
                profile=(SketchSegment)sketch.CreateSpline(coordinates);
            } finally {sketch.AddToDB=addToDatabase;}
            doc.ClearSelection2(true);
            if(profile==null||!profile.Select4(false,null)||!drawing.CreateBreakOutSection(M(radius)))
                throw new Exception(PluginLanguage.Text("无法创建通气塞局部剖。","Could not create the vent plug broken-out section."));
            doc.ClearSelection2(true);
            doc.ForceRebuild3(false);
            if(view.GetFaceHatchCount()==0)
                throw new Exception(PluginLanguage.Text("通气塞剖切未生成剖面线。","The vent plug section has no hatch."));
        }

        static DisplayDimension AddVentDimension(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,
            double[] a,double[] b,bool horizontal,double offset,string prefix=null) {
            var dim=AddEnvelopeReferenceDimension(doc,drawing,math,view,new[]{a,b},horizontal?(a[0]+b[0])/2:offset,
                horizontal?offset:(a[1]+b[1])/2,horizontal,VentDimensionLayer);
            if(dim==null)throw new Exception(PluginLanguage.Text("无法放置通气塞尺寸。","Could not place a vent plug dimension."));
            if(prefix!=null)dim.SetText((int)swDimensionTextParts_e.swDimensionTextPrefix,prefix);
            return dim;
        }

        static void AddVentChamferCallout(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,double[] target,
            double x,double y,double size) {
            doc.ClearSelection2(true);
            drawing.ActivateView(view.GetName2());
            var local=DrawingSketchPoint(math,((Sketch)view.GetSketch()).ModelToSketchTransform,target[0],target[1]);
            var manager=doc.SketchManager;
            bool addToDatabase=manager.AddToDB;
            SketchPoint point;
            try {
                manager.AddToDB=true;
                point=manager.CreatePoint(local[0],local[1],0);
            } finally {manager.AddToDB=addToDatabase;}
            doc.ClearSelection2(true);
            if(point==null||!point.Select4(false,null))
                throw new Exception(PluginLanguage.Text("无法定位通气塞倒角。","Could not locate a vent plug chamfer."));
            var note=doc.InsertNote("C"+size.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture)) as Note;
            if(note==null||!((Annotation)note.GetAnnotation()).SetPosition2(x,y,0))
                throw new Exception(PluginLanguage.Text("无法放置通气塞倒角。","Could not annotate a vent plug chamfer."));
            point.Layer=VentDimensionLayer;
            doc.ClearSelection2(true);
        }

        const string AxialSectionDimensionLayer="ReducerAxialSectionDimensionPoints";
        const string AxialSectionCenterlineLayer="ReducerAxialSectionCenterline";

        static View CreateStandaloneAxialSection(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View parent,
            double x,double y,bool reverseAxis) {
            var section=CreateDrawingSection(doc,drawing,math,parent,new double[3],0,x,y,
                "A",swCreateSectionViewAtOptions_e.swCreateSectionView_NotAligned);
            var origin=DrawingPoint(math,section,new double[3]);
            var along=DrawingPoint(math,section,new[]{.010,0.0,0.0});
            section.Angle+=(reverseAxis?Math.PI:0)-Math.Atan2(along[1]-origin[1],along[0]-origin[0]);
            parent.SetVisible(false,false);
            doc.ForceRebuild3(false);
            if(!section.GetVisible())
                throw new Exception(PluginLanguage.Text("轴向剖视未显示。","The axial section is hidden."));
            // The only visible view on the sheet is the axial section. Its cutting view stays editable.
            for(var note=section.IGetFirstNote();note!=null;note=note.IGetNext())
                ((Annotation)note.GetAnnotation()).Visible=(int)swAnnotationVisibilityState_e.swAnnotationHidden;
            return section;
        }

        static Func<double,double,double[]> AxialSectionProjection(MathUtility math,View section) {
            var origin=DrawingPoint(math,section,new double[3]);
            var unitY=DrawingPoint(math,section,new[]{0.0,.010,0.0});
            var unitZ=DrawingPoint(math,section,new[]{0.0,0.0,.010});
            bool useY=Math.Abs(unitY[1]-origin[1])>Math.Abs(unitZ[1]-origin[1]);
            double sign=Math.Sign((useY?unitY[1]:unitZ[1])-origin[1]);
            return (x,r)=>DrawingPoint(math,section,new[]{M(x),useY?M(r*sign):0,useY?0:M(r*sign)});
        }

        static void DimensionOilRetainingRing(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,Parameters parameters) {
            var rotary=(parameters.rotary_parts??new RotaryPart[0]).FirstOrDefault(part=>part.name=="oil_retaining_ring");
            var profile=rotary==null?null:rotary.section;
            var bounds=(double[])view.GetOutline();
            var at=AxialSectionProjection(math,view);
            if(profile==null) {
                var ring=(parameters.accessories??new Ring[0]).FirstOrDefault(part=>part.name=="oil_retaining_ring");
                if(ring==null)return;
                double station=ring.thickness/2;
                double faceRadius=(ring.inner_diameter+ring.outer_diameter)/4;
                AddAxialSectionDiameter(doc,drawing,math,view,at,station,ring.outer_diameter,bounds[0]-.018);
                AddAxialSectionDiameter(doc,drawing,math,view,at,station,ring.inner_diameter,bounds[2]+.012);
                AddAxialSectionLength(doc,drawing,math,view,at(ring.thickness,-faceRadius),at(0,-faceRadius),bounds[1]-.009);
                var left=at(ring.thickness,0);var right=at(0,0);
                AddAssemblyCenterline(doc,drawing,math,view,AxialSectionCenterlineLayer,left[0]-.005,left[1],right[0]+.005,right[1]);
                return;
            }

            double first=profile.Min(point=>point[0]),last=profile.Max(point=>point[0]);
            double outer=profile.Max(point=>point[1]),bore=profile.Min(point=>point[1]);
            var flange=profile.Where(point=>point[1]==outer).ToArray();
            double flangeStart=flange.Min(point=>point[0]),flangeEnd=flange.Max(point=>point[0]);
            var straightBore=profile.First(point=>point[1]==bore);
            AddAxialSectionDiameter(doc,drawing,math,view,at,flangeStart,outer*2,bounds[0]-.031);
            AddAxialSectionDiameter(doc,drawing,math,view,at,straightBore[0],bore*2,bounds[0]+.002);

            var tapers=profile.Zip(profile.Skip(1).Concat(profile.Take(1)),(a,b)=>new[]{a,b})
                .Where(edge=>Math.Abs(edge[0][0]-edge[1][0])>1e-7&&Math.Abs(edge[0][1]-edge[1][1])>1e-7).ToArray();
            var backTaper=tapers.FirstOrDefault(edge=>edge.Any(point=>Math.Abs(point[0]-last)<1e-7));
            var frontTaper=tapers.FirstOrDefault(edge=>edge.Any(point=>Math.Abs(point[0]-first)<1e-7));
            double upper=bounds[3]+.009;
            if(backTaper!=null) {
                var tip=backTaper.OrderByDescending(point=>point[0]).First();
                var shoulder=backTaper.OrderBy(point=>point[0]).First();
                AddAxialSectionDiameter(doc,drawing,math,view,at,tip[0],tip[1]*2,bounds[0]-.009);
                AddAxialSectionDiameter(doc,drawing,math,view,at,shoulder[0],shoulder[1]*2,bounds[0]-.020);
                AddAxialSectionLength(doc,drawing,math,view,at(tip[0],tip[1]),at(shoulder[0],shoulder[1]),upper);
            } else if(last-flangeEnd>1e-7) {
                double rearRadius=profile.Where(point=>point[0]==last).Max(point=>point[1]);
                AddAxialSectionDiameter(doc,drawing,math,view,at,last,rearRadius*2,bounds[0]-.010);
                AddAxialSectionLength(doc,drawing,math,view,at(last,rearRadius),at(flangeEnd,outer),upper);
            }
            if(flangeEnd-flangeStart>1e-7)
                AddAxialSectionLength(doc,drawing,math,view,at(flangeEnd,outer),at(flangeStart,outer),upper);
            if(frontTaper!=null) {
                var mouth=frontTaper.OrderBy(point=>point[0]).First();
                var shoulder=frontTaper.OrderByDescending(point=>point[0]).First();
                AddAxialSectionDiameter(doc,drawing,math,view,at,shoulder[0],shoulder[1]*2,bounds[2]+.013);
                AddAxialSectionDiameter(doc,drawing,math,view,at,mouth[0],mouth[1]*2,bounds[2]+.024);
                AddAxialSectionLength(doc,drawing,math,view,at(shoulder[0],-shoulder[1]),at(mouth[0],-mouth[1]),bounds[1]-.009);
            }
            var start=at(last,0);var end=at(first,0);
            AddAssemblyCenterline(doc,drawing,math,view,AxialSectionCenterlineLayer,start[0]-.005,start[1],end[0]+.005,end[1]);
        }

        static void DimensionBlankCoverSection(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View section,Cover cover,
            bool dimensionFlange) {
            var at=AxialSectionProjection(math,section);
            var bounds=(double[])section.GetOutline();
            var opening=at(0,0);var back=at(cover.total_thickness,0);
            double shoulder=cover.total_thickness-cover.step_height;
            double stepRadius=cover.step_diameter/2,flangeRadius=cover.outer_diameter/2,recessRadius=cover.inner_recess_diameter/2;
            AddAxialSectionDiameter(doc,drawing,math,section,at,cover.total_thickness,cover.step_diameter,bounds[0]-.010);
            AddAxialSectionDiameter(doc,drawing,math,section,at,0,cover.outer_diameter,bounds[2]+.026);
            AddAxialSectionDiameter(doc,drawing,math,section,at,cover.recess_depth,cover.inner_recess_diameter,bounds[2]+.013);
            if(dimensionFlange)
                AddAxialSectionLength(doc,drawing,math,section,at(shoulder,flangeRadius),at(0,flangeRadius),bounds[3]+.008);
            else
                AddAxialSectionLength(doc,drawing,math,section,at(cover.total_thickness,-stepRadius),at(shoulder,-stepRadius),bounds[1]-.008);
            AddAxialSectionLength(doc,drawing,math,section,at(cover.total_thickness,-stepRadius),at(0,-flangeRadius),bounds[1]-.018);
            AddAxialSectionLength(doc,drawing,math,section,at(cover.recess_depth,recessRadius),at(0,recessRadius),
                at(0,recessRadius*.45)[1],opening[0]+.009);
            AddAssemblyCenterline(doc,drawing,math,section,AxialSectionCenterlineLayer,back[0]-.006,back[1],opening[0]+.006,opening[1]);
        }

        static double[] ThroughCoverStations(double[][] steps,int lengthColumn) {
            var offsets=new double[steps.Length+1];
            for(int i=0;i<steps.Length;i++)offsets[i+1]=offsets[i]+steps[i][lengthColumn];
            return offsets;
        }

        static double[][] ThroughCoverBoreWithinPart(ThroughCover cover,double thickness) {
            // The cutting profile can extend past the end face. Only its intersection with the cover is dimensioned.
            var steps=new List<double[]>();
            double remaining=thickness;
            foreach(var step in cover.inner_steps) {
                if(remaining<=1e-7)break;
                double span=Math.Min(remaining,step[2]);
                steps.Add(new[]{step[0],step[0]+(step[1]-step[0])*span/step[2],span});
                remaining-=span;
            }
            return steps.ToArray();
        }

        static void DimensionThroughCoverSection(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View section,ThroughCover cover) {
            var outer=cover.outer_steps;
            var external=ThroughCoverStations(outer,1);
            double length=external.Last();
            var inner=ThroughCoverBoreWithinPart(cover,length);
            var internalSteps=ThroughCoverStations(inner,2);
            var at=AxialSectionProjection(math,section);
            var start=at(0,0);
            var end=at(length,0);
            var bounds=(double[])section.GetOutline();
            double below=bounds[1]-.009;
            AddAxialSectionLength(doc,drawing,math,section,at(0,-outer[0][0]/2),at(length,-outer.Last()[0]/2),below-.016);
            if(outer.Length>1) {
                AddAxialSectionLength(doc,drawing,math,section,at(0,-outer[0][0]/2),at(external[1],-outer[0][0]/2),below);
                AddAxialSectionLength(doc,drawing,math,section,at(external[outer.Length-1],-outer.Last()[0]/2),
                    at(length,-outer.Last()[0]/2),below);
            }
            double flangeDiameter=outer.Max(item=>item[0]);
            int flange=Array.FindIndex(outer,step=>step[0]==flangeDiameter);
            if(flange>0&&flange<outer.Length-1)AddAxialSectionLength(doc,drawing,math,section,
                at(external[flange],-outer[flange][0]/2),at(length,-outer.Last()[0]/2),below-.008);

            double rearDiameter=outer[0][0],frontDiameter=outer.Last()[0];
            AddAxialSectionDiameter(doc,drawing,math,section,at,external[1]/2,rearDiameter,bounds[0]-.013,
                outer.Count(step=>Math.Abs(step[0]-rearDiameter)<1e-7));
            if(frontDiameter!=rearDiameter)
                AddAxialSectionDiameter(doc,drawing,math,section,at,length,frontDiameter,bounds[2]+.026,
                    outer.Count(step=>Math.Abs(step[0]-frontDiameter)<1e-7));
            if(flangeDiameter!=rearDiameter&&flangeDiameter!=frontDiameter)
                AddAxialSectionDiameter(doc,drawing,math,section,at,external[flange+1],flangeDiameter,bounds[2]+.035);

            int boreIndex=Math.Max(0,Array.FindIndex(inner,step=>Math.Abs(step[0]-step[1])<1e-7));
            double bore=inner[boreIndex][0];
            double boreStation=internalSteps[boreIndex];
            AddAxialSectionDiameter(doc,drawing,math,section,at,boreStation,bore,at(boreStation+inner[boreIndex][2]*.46,0)[0]);
            bool rearTaper=inner[0][0]!=bore&&boreIndex>0;
            if(rearTaper) {
                AddAxialSectionDiameter(doc,drawing,math,section,at,0,inner[0][0],bounds[0]+.002);
                AddAxialSectionLength(doc,drawing,math,section,at(0,inner[0][0]/2),at(boreStation,bore/2),
                    at(0,bore*.21)[1],start[0]+.006);
            }
            var entrance=inner.Last();
            double entranceStart=internalSteps[inner.Length-1];
            bool taperStartsAtBore=Math.Abs(entrance[0]-bore)<1e-7&&Math.Abs(entrance[1]-bore)>1e-7;
            if(entrance[0]!=bore)AddAxialSectionDiameter(doc,drawing,math,section,at,entranceStart,entrance[0],bounds[2]+.008);
            if(entrance[1]!=bore&&entrance[1]!=entrance[0]) {
                AddAxialSectionDiameter(doc,drawing,math,section,at,length,entrance[1],bounds[2]+.017);
                double row=at(length,-bore*.30)[1];
                if(taperStartsAtBore&&entranceStart>1e-7)
                    AddAxialSectionLength(doc,drawing,math,section,at(0,-inner[0][0]/2),at(entranceStart,-bore/2),row);
                else
                    AddAxialSectionLength(doc,drawing,math,section,at(entranceStart,-entrance[0]/2),at(length,-entrance[1]/2),row);
            }

            int groove=Array.FindIndex(inner,boreIndex+1,step=>Math.Abs(step[0]-step[1])<1e-7&&step[0]>bore+1e-7);
            if(groove>0) {
                int first=inner[groove-1][0]<inner[groove][0]?groove-1:groove;
                int last=groove+1<inner.Length&&inner[groove+1][1]<inner[groove][1]?groove+1:groove;
                double rear=internalSteps[groove],front=internalSteps[groove+1],radius=inner[groove][0]/2;
                AddAxialSectionDiameter(doc,drawing,math,section,at,rear,inner[groove][0],bounds[0]-.005);
                AddAxialSectionLength(doc,drawing,math,section,at(rear,radius),at(front,radius),bounds[3]+.008);
                double row=at(0,bore*.32)[1];
                double grooveStart=internalSteps[first],grooveEnd=internalSteps[last+1];
                if(first!=groove||last!=groove)
                    AddAxialSectionLength(doc,drawing,math,section,at(grooveStart,bore/2),at(grooveEnd,bore/2),row);
                if(rear-grooveStart>1e-7&&grooveEnd-front>1e-7) {
                    double rampRow=at(0,-bore*(taperStartsAtBore?.17:.30))[1];
                    AddAxialSectionLength(doc,drawing,math,section,at(grooveStart,-bore/2),at(rear,-radius),rampRow);
                }
                double locatingFace=taperStartsAtBore?entranceStart:length;
                double locatingRadius=(taperStartsAtBore?bore:entrance[1])/2;
                if(locatingFace-grooveEnd>1e-7)
                    AddAxialSectionLength(doc,drawing,math,section,at(grooveEnd,bore/2),at(locatingFace,locatingRadius),row);
            }
            AddAssemblyCenterline(doc,drawing,math,section,AxialSectionCenterlineLayer,start[0]-.005,start[1],end[0]+.005,end[1]);
        }

        static void AddAxialSectionDiameter(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,
            Func<double,double,double[]> at,double station,double diameter,double x,int count=1) {
            var a=at(station,-diameter/2);var b=at(station,diameter/2);
            var dimension=AddEnvelopeReferenceDimension(doc,drawing,math,view,new[]{a,b},x,(a[1]+b[1])/2,false,AxialSectionDimensionLayer);
            if(dimension==null)throw new Exception(PluginLanguage.Text("无法标注剖视图直径。","Could not dimension a diameter in the axial section."));
            dimension.SetText((int)swDimensionTextParts_e.swDimensionTextPrefix,count>1?count+" × <MOD-DIAM>":"<MOD-DIAM>");
        }

        static void AddAxialSectionLength(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,
            double[] a,double[] b,double y,double? textX=null) {
            if(AddEnvelopeReferenceDimension(doc,drawing,math,view,new[]{a,b},textX??(a[0]+b[0])/2,y,true,AxialSectionDimensionLayer)==null)
                throw new Exception(PluginLanguage.Text("无法标注剖视图轴向尺寸。","Could not place an axial dimension in the section."));
        }

        static void AddOilCoverSphereRadius(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,
            Func<double,double,double[]> at,double axisCenter,double radius,double radialExtent,string layer,bool upper) {
            if(!drawing.ActivateView(view.GetName2()))return;
            var transform=((Sketch)view.GetSketch()).ModelToSketchTransform;
            var center=at(axisCenter,0);
            double sign=upper?1:-1, first=radialExtent*.24,last=radialExtent*.95;
            var a=at(axisCenter-Math.Sqrt(radius*radius-first*first),first*sign);
            var b=at(axisCenter-Math.Sqrt(radius*radius-last*last),last*sign);
            var c=DrawingSketchPoint(math,transform,center[0],center[1]);
            var start=DrawingSketchPoint(math,transform,a[0],a[1]);var stop=DrawingSketchPoint(math,transform,b[0],b[1]);
            double cross=(start[0]-c[0])*(stop[1]-c[1])-(start[1]-c[1])*(stop[0]-c[0]);
            var manager=doc.SketchManager;
            bool addToDatabase=manager.AddToDB;
            SketchSegment arc;
            try {
                manager.AddToDB=true;
                arc=manager.CreateArc(c[0],c[1],0,start[0],start[1],0,stop[0],stop[1],0,(short)Math.Sign(cross));
            } finally {manager.AddToDB=addToDatabase;}
            doc.ClearSelection2(true);
            var atText=at(axisCenter-radius+(upper?11:9),radialExtent*(upper?.47:-.49));
            if(arc==null||!arc.Select4(false,null))throw new Exception(PluginLanguage.Text("无法定位球面半径。","Could not locate a spherical radius."));
            var dimension=(DisplayDimension)(doc.AddRadialDimension2(atText[0],atText[1],0)??doc.AddDimension2(atText[0],atText[1],0));
            if(dimension==null||Math.Abs(dimension.GetDimension2(0).SystemValue-M(radius))>1e-6)
                throw new Exception(PluginLanguage.Text("无法标注球面半径。","Could not annotate a spherical radius.")+
                    " ("+radius+" / "+(dimension==null?"-":(dimension.GetDimension2(0).SystemValue*1000).ToString())+")");
            dimension.SetText((int)swDimensionTextParts_e.swDimensionTextPrefix,"S");
            dimension.ShortenedRadius=true;
            dimension.GetDimension2(0).DrivenState=(int)swDimensionDrivenState_e.swDimensionDriven;
            arc.Layer=layer;
            doc.ClearSelection2(true);
        }

        static void DimensionOilCoverEnd(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,AuxiliarySpec spec,string layer) {
            for(var thread=view.IGetFirstCThread();thread!=null;thread=thread.IGetNext())
                thread.IGetAnnotation().Visible=(int)swAnnotationVisibilityState_e.swAnnotationHidden;
            var center=DrawingPoint(math,view,new double[3]);
            var rims=VisibleAssemblyEntities<Edge>(view,null,swViewEntityType_e.swViewEntityType_Edge)
                .Select(edge=>new{edge,curve=edge.IGetCurve()}).Where(item=>item.curve!=null&&item.curve.IsCircle())
                .Where(item=>Math.Abs(((double[])item.curve.CircleParams)[6]-M(spec.outer_arc_height))<1e-6).ToArray();
            double rim=M(spec.outer_arc_height)*view.ScaleDecimal;
            doc.ClearSelection2(true);
            drawing.ActivateView(view.GetName2());
            if(rims.Length==0||!view.SelectEntity(rims[0].edge,false)||
                doc.AddDiameterDimension2(center[0]-.014,center[1]+.010,0)==null)
                throw new Exception(PluginLanguage.Text("无法标注油标盖头部外径。","Could not dimension the oil cover head diameter."));
            doc.ClearSelection2(true);
            double half=M(spec.hex_diameter*Math.Cos(Math.PI/6)/2)*view.ScaleDecimal;
            double flatsEnd=center[1]-M(spec.hex_diameter/4)*view.ScaleDecimal;
            AddOilCoverDimension(doc,drawing,math,view,new[]{center[0]-half,flatsEnd},new[]{center[0]+half,flatsEnd},
                center[0],center[1]-rim-.012,true,layer);
        }

        static DisplayDimension AddOilCoverDimension(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,
            double[] a,double[] b,double x,double y,bool horizontal,string layer,string prefix=null) {
            var dim=AddEnvelopeReferenceDimension(doc,drawing,math,view,new[]{a,b},x,y,horizontal,layer);
            if(dim==null)throw new Exception(PluginLanguage.Text("无法标注油标盖尺寸。","Could not dimension the oil cover."));
            if(prefix!=null)dim.SetText((int)swDimensionTextParts_e.swDimensionTextPrefix,prefix);
            return dim;
        }

        static void DimensionIndicatorScallop(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,AuxiliarySpec spec,
            double[] center,double radius) {
            drawing.ActivateView(view.GetName2());
            var edges=VisibleAssemblyEntities<Edge>(view,null,swViewEntityType_e.swViewEntityType_Edge);
            var scallop=edges.Select(edge=>new{edge,curve=edge.IGetCurve()}).Where(item=>item.curve!=null&&item.curve.IsCircle())
                .Select(item=>new{item.edge,circle=(double[])item.curve.CircleParams})
                .Where(item=>Math.Abs(item.circle[6]-M(spec.scallop_radius))<1e-6)
                .OrderBy(item=>DrawingPoint(math,view,item.circle.Take(3).ToArray())[0]).FirstOrDefault();
            doc.ClearSelection2(true);
            if(scallop==null||!view.SelectEntity(scallop.edge,false)||
                doc.AddRadialDimension2(center[0]-radius*.32,center[1]+radius*.23,0)==null)
                throw new Exception(PluginLanguage.Text("无法标注凹口圆弧半径。","Could not annotate the scallop radius."));
            doc.ClearSelection2(true);
        }

        static void DimensionIndicatorSection(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,AuxiliarySpec spec,
            string pointLayer) {
            var front=DrawingPoint(math,view,new double[3]);
            var back=DrawingPoint(math,view,new[]{M(spec.height),0.0,0.0});
            var floor=DrawingPoint(math,view,new[]{M(spec.front_thickness),0.0,0.0});
            if(Math.Abs(back[1]-front[1])>1e-6)
                throw new Exception(PluginLanguage.Text("旋转剖视的轴向与图纸方向不一致。","The aligned section axis is not horizontal."));
            double x=(front[0]+back[0])/2,y=front[1], scale=view.ScaleDecimal;
            double inner=M(spec.inner_diameter/2)*scale,outer=M(spec.outer_diameter/2)*scale;
            double right=Math.Max(front[0],back[0]);
            var specs=new[]{
                new[]{front[0],y+outer,back[0],y+outer,x,y+outer+.009},
                new[]{front[0],y-outer,floor[0],y-inner,(front[0]+floor[0])/2,y-outer-.012},
                new[]{back[0],y-inner,back[0],y+inner,right+.015,y},
                new[]{back[0],y-outer,back[0],y+outer,right+.032,y}
            };
            for(int i=0;i<specs.Length;i++) {
                var p=specs[i];
                var dimension=AddEnvelopeReferenceDimension(doc,drawing,math,view,
                    new[]{new[]{p[0],p[1]},new[]{p[2],p[3]}},p[4],p[5],i<2,pointLayer);
                if(dimension==null)throw new Exception(PluginLanguage.Text("无法标注油位指示片剖视尺寸。","Could not dimension the oil level indicator section."));
                if(i>=2)dimension.SetText((int)swDimensionTextParts_e.swDimensionTextPrefix,"<MOD-DIAM>");
            }
        }

        static void AddGearPitchCircle(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,double pitchRadius) {
            const string layer="ReducerPitchCircle";
            drawing.CreateLayer2(layer,"Gear pitch circle",0,(int)swLineStyles_e.swLineCENTER,(int)swLineWeights_e.swLW_THIN,true,true);
            doc.ClearSelection2(true);
            if(!drawing.ActivateView(view.GetName2()))return;
            var point=DrawingPoint(math,view,new[]{0.0,0,0});
            var center=DrawingSketchPoint(math,((Sketch)view.GetSketch()).ModelToSketchTransform,point[0],point[1]);
            var circle=doc.SketchManager.CreateCircleByRadius(center[0],center[1],0,pitchRadius);
            if(circle!=null)circle.Layer=layer;
            doc.ClearSelection2(true);
        }

        const string DrivenGearDimensionLayer="ReducerDrivenGearDimensionPoints";
        const string DrivenGearAxisLayer="ReducerDrivenGearCenterlines";

        static void DrawDrivenGearFace(SldWorks app,ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,GearTrainSpec gear) {
            var geometry=GearDrawingGeometry("driven_gear",0,gear.driven_width,gear.module,gear.driven_teeth,gear.helix_angle);
            HideProjectedGearTeeth(doc,drawing,view,null,geometry);
            if(!drawing.ActivateView(view.GetName2()))
                throw new Exception(PluginLanguage.Text("无法激活从动齿轮主视图。","Could not activate the driven gear face view."));
            var center=DrawingPoint(math,view,new double[3]);
            var sketchCenter=DrawingSketchPoint(math,((Sketch)view.GetSketch()).ModelToSketchTransform,center[0],center[1]);
            DrawGearCircle(doc,drawing,sketchCenter,geometry.tip,"ReducerGearTipCircle",
                PluginLanguage.Text("齿顶圆","Tip circle"),swLineStyles_e.swLineCONTINUOUS,swLineWeights_e.swLW_THICK);
            DrawGearCircle(doc,drawing,sketchCenter,geometry.pitch,"ReducerPitchCircle",
                PluginLanguage.Text("分度圆","Pitch circle"),swLineStyles_e.swLineCENTER,swLineWeights_e.swLW_THIN);
            DrawGearCircle(doc,drawing,sketchCenter,geometry.root,"ReducerGearRootCircle",
                PluginLanguage.Text("齿根圆","Root circle"),swLineStyles_e.swLineCONTINUOUS,swLineWeights_e.swLW_THIN);

            WithDrawingDimensionLayers(app,doc,drawing,DrivenGearDimensionLayer,
                PluginLanguage.Text("从动齿轮尺寸定位点","Driven gear dimension points"),DrivenGearAxisLayer,
                PluginLanguage.Text("齿轮中心线","Gear centerlines"),()=>{
                    double reach=geometry.tip*view.ScaleDecimal+.004;
                    AddAssemblyCenterline(doc,drawing,math,view,DrivenGearAxisLayer,center[0]-reach,center[1],center[0]+reach,center[1]);
                    AddAssemblyCenterline(doc,drawing,math,view,DrivenGearAxisLayer,center[0],center[1]-reach,center[0],center[1]+reach);
                    DimensionDrivenGearKeyway(doc,drawing,math,view,gear);
                });
        }

        static void DrawGearCircle(ModelDoc2 doc,DrawingDoc drawing,double[] center,double radius,string layer,string label,
            swLineStyles_e style,swLineWeights_e weight) {
            drawing.CreateLayer2(layer,label,0,(int)style,(int)weight,true,true);
            var manager=doc.SketchManager;
            bool addToDatabase=manager.AddToDB;
            SketchSegment circle;
            try {
                manager.AddToDB=true;
                circle=manager.CreateCircleByRadius(center[0],center[1],0,radius);
            } finally {manager.AddToDB=addToDatabase;}
            if(circle==null)throw new Exception(PluginLanguage.Text("无法绘制","Could not draw the ")+label);
            circle.Layer=layer;
            circle.Style=(int)style;
            circle.Width=(int)weight;
        }

        static void DimensionDrivenGearKeyway(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,GearTrainSpec gear) {
            double radius=M(gear.driven_bore/2);
            double halfWidth=M(gear.driven_key_width/2),floor=radius+M(gear.driven_key_depth);
            var left=DrawingPoint(math,view,new[]{0.0,-halfWidth,floor});
            var right=DrawingPoint(math,view,new[]{0.0,halfWidth,floor});
            var opposite=DrawingPoint(math,view,new[]{0.0,0,-radius});
            var center=DrawingPoint(math,view,new double[3]);
            double scale=view.ScaleDecimal;
            var width=AddEnvelopeReferenceDimension(doc,drawing,math,view,new[]{left,right},center[0],
                Math.Max(left[1],right[1])+.007,true,DrivenGearDimensionLayer);
            var height=AddEnvelopeReferenceDimension(doc,drawing,math,view,new[]{opposite,right},
                center[0]+radius*scale+.010,(opposite[1]+right[1])/2,false,DrivenGearDimensionLayer);
            if(width==null||height==null)
                throw new Exception(PluginLanguage.Text("无法标注从动齿轮键槽尺寸。","Could not dimension the driven gear keyway."));
        }

        static void DrawShaftSections(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,Parameters p,string stem,double height,double width=0) {
            var shaft=p.schema_version==5?p.two_stage.shafts.FirstOrDefault(s=>s.name+"_shaft"==stem):null;
            bool detailedPinion=stem=="drive_gear_shaft"&&p.gears!=null;
            bool detailedDrivenShaft=stem=="driven_shaft"&&p.schema_version!=5;
            var sections=shaft!=null?shaft.sections:stem=="drive_gear_shaft"&&p.gears!=null?p.gears.high_sections:null;
            var keys=shaft!=null?shaft.keyways:stem=="drive_gear_shaft"&&p.gears!=null?new[]{p.gears.high_keyway}:p.keyways;
            keys=(keys??new Keyway[0]).Where(key=>key!=null).OrderBy(key=>key.start).ToArray();
            for(int i=0;i<keys.Length;i++) {
                var key=keys[i];
                var cut=new[]{M(key.start+key.length/2),0.0,0};
                var at=DrawingPoint(math,view,cut);
                double x=at[0],y=height*(i%2==0?.40:.46);
                // Leave the length dimension and the A-A label on separate rows.
                if(detailedPinion)y=height*.315;
                if(detailedDrivenShaft&&i==0&&width>height) {
                    x=Math.Min(x,width*.26);
                    y=height*.31;
                }
                if(detailedDrivenShaft&&keys.Length==2&&i==1) {
                    var parentBounds=(double[])view.GetOutline();
                    double radius=M(key.diameter/2)*view.ScaleDecimal;
                    double beside=parentBounds[2]+.035+radius;
                    if(beside+radius+.018<width-.010) {
                        x=beside;
                        y=at[1];
                    }
                }
                var section=CreateDrawingSection(doc,drawing,math,view,cut,1,x,y,
                    ((char)('A'+i)).ToString(),swCreateSectionViewAtOptions_e.swCreateSectionView_NotAligned|
                    swCreateSectionViewAtOptions_e.swCreateSectionView_DisplaySurfaceCut);
                if(detailedPinion||detailedDrivenShaft) {
                    DimensionShaftKeySection(doc,drawing,math,section,key,cut[0],detailedPinion?sections[0].diameter:key.diameter,
                        detailedPinion?PinionDimensionPointsLayer:DrivenShaftDimensionLayer);
                    continue;
                }
                var points=DrawingVertices(section).OrderBy(point=>point.position[2]).ToArray();
                if(points.Length>=2&&Math.Abs(points[0].position[2]-points[1].position[2])<1e-6&&
                    Math.Abs(Math.Abs(points[0].position[1]-points[1].position[1])-M(key.width))<1e-6) {
                    var bounds=(double[])section.GetOutline();
                    AddDrawingDimension(doc,section,points[0].entity,points[1].entity,bounds[2]+.006,((double[])section.Position)[1],false);
                }
            }
            double total=sections==null?p.shaft_segments.Sum(segment=>segment.length):sections.Sum(section=>section.length);
            if(sections!=null) {
                double start=0;
                foreach(var section in sections) {
                    if(section.kind=="gear")DrawPinionBreakout(doc,drawing,math,view,start,section);
                    start+=section.length;
                }
            }
            if(!detailedPinion&&!detailedDrivenShaft)AddShaftLengthDimension(doc,view,M(total));
        }

        static void InsertGearData(ModelDoc2 doc,DrawingDoc drawing,GearTrainSpec gear,int teeth,double x,double y,
            swBOMConfigurationAnchorType_e anchor) {
            drawing.ActivateView("");
            doc.ClearSelection2(true);
            var table=drawing.InsertTableAnnotation2(false,x,y,(int)anchor,"",3,2);
            if(table==null)throw new Exception(PluginLanguage.Text("无法插入齿轮参数表。","Could not add the gear data table."));
            table.SetColumnWidth(0,.030,0);
            table.SetColumnWidth(1,.018,0);
            var names=new[]{PluginLanguage.Text("模数","Module"),PluginLanguage.Text("齿数","Teeth"),PluginLanguage.Text("压力角","Pressure angle")};
            var values=new[]{gear.module.ToString("0.###"),teeth.ToString(),gear.pressure_angle.ToString("0.###")+"°"};
            for(int row=0;row<names.Length;row++) {
                table.set_Text2(row,0,true,names[row]);
                table.set_Text2(row,1,true,values[row]);
            }
            FormatDrawingTable(table,.003,.008);
        }

        static void DimensionPinionShaft(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,GearTrainSpec gear) {
            var sections=gear.high_sections;
            var stations=new double[sections.Length+1];
            var diameters=sections.Select(s=>s.kind=="gear"
                ?2*GearToothGeometry(gear.module,gear.pinion_teeth,gear.pressure_angle,gear.helix_angle).tip:s.diameter).ToArray();
            for(int i=0;i<sections.Length;i++)stations[i+1]=stations[i]+sections[i].length;
            var zero=DrawingPoint(math,view,new double[3]);
            double yProjection=DrawingPoint(math,view,new[]{0.0,1,0})[1]-zero[1];
            double zProjection=DrawingPoint(math,view,new[]{0.0,0,1})[1]-zero[1];
            bool yVertical=Math.Abs(yProjection)>Math.Abs(zProjection);
            double direction=Math.Sign(yVertical?yProjection:zProjection);
            Func<double,double,double[]> point=(x,r)=>DrawingPoint(math,view,
                new[]{M(x),yVertical?M(r)*direction:0,yVertical?0:M(r)*direction});
            var box=(double[])view.GetOutline();
            double[] upper=stations.Select((station,i)=>i==0?diameters[0]/2:
                i==sections.Length?diameters[i-1]/2:Math.Max(diameters[i-1],diameters[i])/2).ToArray();
            for(int i=0;i<sections.Length;i++) {
                var first=point(stations[i],upper[i]); var last=point(stations[i+1],upper[i+1]);
                double lane=sections[i].length*view.ScaleDecimal<7?.019:.008;
                AddPinionDimension(doc,drawing,math,view,first,last,(first[0]+last[0])/2,box[3]+lane,true);
            }
            var origin=point(0,-diameters[0]/2);
            var end=point(stations.Last(),-diameters.Last()/2);
            var overall=AddPinionDimension(doc,drawing,math,view,origin,end,
                origin[0]+(end[0]-origin[0])*.75,box[1]-.024,true);
            overall.ShowParenthesis=true;

            foreach(var group in Enumerable.Range(0,sections.Length).GroupBy(i=>new{sections[i].kind,diameter=diameters[i]})) {
                int index=group.First();
                double radius=diameters[index]/2;
                double middle=(stations[index]+stations[index+1])/2;
                var low=point(middle,-radius); var high=point(middle,radius);
                double textX=(low[0]+high[0])/2;
                if(index==0)textX=box[0]-.010;
                else if(index==sections.Length-1)textX=box[2]+.010;
                else if(sections[index].length*view.ScaleDecimal<7)textX+=.004;
                double textY=(low[1]+high[1])/2;
                if(index>0&&index<sections.Length-1)textY=box[1]-(index%2==0?.006:.013);
                string prefix=(group.Count()>1?group.Count()+"× ":"")+"<MOD-DIAM>";
                AddPinionDimension(doc,drawing,math,view,low,high,textX,textY,false,prefix);
            }
            var key=gear.high_keyway;
            if(key==null)return;
            var start=point(key.start,0); var stop=point(key.start+key.length,0);
            if(key.start>1e-6)
                AddPinionDimension(doc,drawing,math,view,origin,start,(origin[0]+start[0])/2,box[1]-.015,true);
            AddPinionDimension(doc,drawing,math,view,start,stop,(start[0]+stop[0])/2,box[1]-.015,true);
        }

        const string DrivenShaftDimensionLayer="ReducerDrivenShaftDimensionPoints";
        const string DrivenShaftAxisLayer="ReducerDrivenShaftCenterline";

        static void DimensionDrivenShaft(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,Segment[] segments,Keyway[] keys) {
            var at=AxialSectionProjection(math,view);
            var box=(double[])view.GetOutline();
            var stations=new double[segments.Length+1];
            for(int i=0;i<segments.Length;i++)stations[i+1]=stations[i]+segments[i].length;
            var shoulders=stations.Select((x,i)=>at(x,Math.Max(segments[Math.Max(0,i-1)].diameter,
                segments[Math.Min(i,segments.Length-1)].diameter)/2)).ToArray();

            for(int i=0;i<segments.Length;i++) {
                var left=shoulders[i]; var right=shoulders[i+1];
                if(segments.Length>1) {
                    double lengthRow=segments[i].length*view.ScaleDecimal<7?.022:.014;
                    AddShaftDimension(doc,drawing,math,view,left,right,(left[0]+right[0])/2,box[3]+lengthRow,true,DrivenShaftDimensionLayer);
                }

                double station=(stations[i]+stations[i+1])/2;
                var low=at(station,-segments[i].diameter/2); var high=at(station,segments[i].diameter/2);
                double labelX=i==0?box[0]-.010:i==segments.Length-1?box[2]+.010:high[0];
                double labelY=i==0||i==segments.Length-1?(high[1]+low[1])/2:low[1]-.004;
                AddShaftDimension(doc,drawing,math,view,low,high,labelX,labelY,false,DrivenShaftDimensionLayer,"<MOD-DIAM>");
            }

            var first=shoulders[0]; var last=shoulders.Last();
            var overall=AddShaftDimension(doc,drawing,math,view,first,last,(first[0]+last[0])/2,box[3]+.026,true,DrivenShaftDimensionLayer);
            if(segments.Length>1)overall.ShowParenthesis=true;

            foreach(var key in keys??new Keyway[0]) {
                double keyEnd=key.start+key.length;
                var start=at(key.start,0); var end=at(keyEnd,0);
                double lengthY=box[1]-.015;
                AddShaftDimension(doc,drawing,math,view,start,end,(start[0]+end[0])/2,lengthY,true,DrivenShaftDimensionLayer);
                int index=0;
                while(index<segments.Length&&(key.start<stations[index]-1e-8||keyEnd>stations[index+1]+1e-8||
                    Math.Abs(segments[index].diameter-key.diameter)>1e-8))index++;
                if(index==segments.Length)continue;
                bool fromLeft=key.start-stations[index]>1e-8;
                double offset=fromLeft?key.start-stations[index]:stations[index+1]-keyEnd;
                if(offset<=1e-8)continue;
                var shoulder=at(fromLeft?stations[index]:stations[index+1],0);
                var slotEnd=fromLeft?start:end;
                double labelX=offset*view.ScaleDecimal>=7?(shoulder[0]+slotEnd[0])/2:shoulder[0]+(fromLeft?-.005:.005);
                AddShaftDimension(doc,drawing,math,view,shoulder,slotEnd,labelX,lengthY,true,DrivenShaftDimensionLayer);
            }
            double centerY=at(0,0)[1];
            AddAssemblyCenterline(doc,drawing,math,view,DrivenShaftAxisLayer,first[0]-.003,centerY,last[0]+.003,centerY);
        }

        static void DimensionShaftKeySection(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View section,
            Keyway key,double station,double diameter,string layer) {
            var center=DrawingPoint(math,section,new[]{station,0,0});
            double radius=M(diameter/2)*section.ScaleDecimal;
            double floor=M(diameter/2-key.depth);
            var first=DrawingPoint(math,section,new[]{station,-M(key.width/2),floor});
            var second=DrawingPoint(math,section,new[]{station,M(key.width/2),floor});
            var outside=DrawingPoint(math,section,new[]{station,0,-M(diameter/2)});
            var seat=DrawingPoint(math,section,new[]{station,0,floor});
            bool widthHorizontal=Math.Abs(second[0]-first[0])>Math.Abs(second[1]-first[1]);
            AddShaftDimension(doc,drawing,math,section,first,second,widthHorizontal?center[0]:center[0]+radius+.008,
                widthHorizontal?center[1]-radius-.007:center[1],widthHorizontal,layer);
            AddShaftDimension(doc,drawing,math,section,outside,seat,widthHorizontal?center[0]-radius-.008:center[0],
                widthHorizontal?center[1]:center[1]-radius-.009,!widthHorizontal,layer);
        }

        const string PinionDimensionPointsLayer="ReducerPinionDimensionPoints";

        static DisplayDimension AddPinionDimension(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,double[] first,double[] second,
            double x,double y,bool horizontal,string prefix=null) {
            return AddShaftDimension(doc,drawing,math,view,first,second,x,y,horizontal,PinionDimensionPointsLayer,prefix);
        }

        static DisplayDimension AddShaftDimension(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,double[] first,double[] second,
            double x,double y,bool horizontal,string layer,string prefix=null) {
            var dimension=AddEnvelopeReferenceDimension(doc,drawing,math,view,new[]{first,second},x,y,horizontal,layer);
            if(dimension==null)throw new Exception(PluginLanguage.Text("无法放置轴的尺寸标注。","Could not create a shaft dimension."));
            if(prefix!=null)dimension.SetText((int)swDimensionTextParts_e.swDimensionTextPrefix,prefix);
            return dimension;
        }

        static void AddShaftLengthDimension(ModelDoc2 doc,View view,double length) {
            Edge left=null,right=null;
            var edges=(object[])view.GetVisibleEntities2(null,(int)swViewEntityType_e.swViewEntityType_Edge)??new object[0];
            foreach(Edge edge in edges) {
                var curve=edge.IGetCurve();
                if(curve==null||!curve.IsCircle())continue;
                var circle=(double[])curve.CircleParams;
                if(Math.Abs(circle[3])<.999)continue;
                if(Math.Abs(circle[0])<1e-6)left=edge;
                if(Math.Abs(circle[0]-length)<1e-6)right=edge;
            }
            if(left==null||right==null)return;
            var bounds=(double[])view.GetOutline();
            AddDrawingDimension(doc,view,left,right,(bounds[0]+bounds[2])/2,bounds[3]+.014,true);
        }

        static void DrawPinionBreakout(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,double station,GearShaftSection gear) {
            var left=DrawingPoint(math,view,new[]{M(station),0.0,0});
            var right=DrawingPoint(math,view,new[]{M(station+gear.length),0.0,0});
            double x=left[0],length=right[0]-left[0],y=left[1];
            double r=M(gear.diameter/2)*view.ScaleDecimal;
            double[] outline={
                x+length*.08,y+r*.70,0, x+length*.18,y+r*.60,0, x+length*.36,y+r*.67,0,
                x+length*.57,y+r*.60,0, x+length*.78,y+r*.69,0, x+length*.92,y+r*.63,0,
                x+length*.94,y+r*1.4,0, x+length*.06,y+r*1.4,0, x+length*.08,y+r*.70,0
            };
            var transform=((Sketch)view.GetSketch()).ModelToSketchTransform;
            for(int i=0;i<outline.Length;i+=3) {
                var point=DrawingSketchPoint(math,transform,outline[i],outline[i+1]);
                outline[i]=point[0];outline[i+1]=point[1];
            }
            doc.ClearSelection2(true);
            if(!drawing.ActivateView(view.GetName2()))throw new Exception(PluginLanguage.Text("无法进入主动齿轮轴局部剖视的母视图。","Could not activate the parent view for the pinion shaft broken-out section."));
            var profile=(SketchSegment)doc.SketchManager.CreateSpline(outline);
            doc.ClearSelection2(true);
            if(profile==null||!profile.Select4(false,null)||!drawing.CreateBreakOutSection(M(gear.diameter/2)))
                throw new Exception(PluginLanguage.Text("主动齿轮轴齿部局部剖视创建失败。","Could not create the broken-out section of the pinion teeth."));
            doc.ClearSelection2(true);
        }

        const string CoverDimensionLayer="ReducerCoverDimensionPoints";
        const string CoverAxisLayer="ReducerCoverCenterlines";

        sealed class CoverCircle {
            public Edge Edge;
            public double[] Geometry;
        }

        static CoverCircle[] CoverCircles(View view) {
            return VisibleAssemblyEntities<Edge>(view,null,swViewEntityType_e.swViewEntityType_Edge)
                .Select(edge=>new{edge,curve=edge.IGetCurve()}).Where(item=>item.curve!=null&&item.curve.IsCircle())
                .Select(item=>new CoverCircle{Edge=item.edge,Geometry=(double[])item.curve.CircleParams}).ToArray();
        }

        static void DrawHousingCoverDetails(SldWorks app,ModelDoc2 doc,DrawingDoc drawing,MathUtility math,ModelDoc2 source,
            View elevation,View plan,Parameters parameters,double width,double height,bool firstAngle) {
            var features=parameters.housing.upper;
            var datum=parameters.assembly_layout;
            plan.AlignWithView((int)swAlignViewTypes_e.swAlignViewVerticalOrigin,elevation);
            var section=CreateDrawingSection(doc,drawing,math,plan,new[]{M(datum.low_center_x),0.0,0.0},1,
                width*.77,height*(firstAngle?.77:.33),"A",swCreateSectionViewAtOptions_e.swCreateSectionView_NotAligned);
            section.Angle=Math.PI/2;
            doc.ForceRebuild3(false);
            WithCastingDimensionLayers(app,doc,drawing,()=>{
                DimensionCoverElevation(doc,drawing,math,elevation,parameters);
                DimensionCoverPlan(doc,drawing,math,plan,parameters);
                DimensionCoverSection(doc,drawing,math,section,source,features,datum.low_center_x);
                DimensionCoverInspection(doc,drawing,math,elevation,plan,features,width,height,firstAngle);
            });
        }

        static void WithCastingDimensionLayers(SldWorks app,ModelDoc2 doc,DrawingDoc drawing,Action dimension) {
            WithDrawingDimensionLayers(app,doc,drawing,CoverDimensionLayer,
                PluginLanguage.Text("箱体尺寸定位点","Housing dimension points"),CoverAxisLayer,
                PluginLanguage.Text("箱体中心线","Housing centerlines"),dimension);
        }

        static void WithDrawingDimensionLayers(SldWorks app,ModelDoc2 doc,DrawingDoc drawing,
            string points,string pointDescription,string axes,string axisDescription,Action dimension) {
            var layers=(LayerMgr)doc.GetLayerManager();
            string active=layers.GetCurrentLayer();
            drawing.CreateLayer2(points,pointDescription,0,
                (int)swLineStyles_e.swLineCONTINUOUS,(int)swLineWeights_e.swLW_THIN,true,false);
            drawing.CreateLayer2(axes,axisDescription,0,
                (int)swLineStyles_e.swLineCENTER,(int)swLineWeights_e.swLW_THIN,true,true);
            layers.SetCurrentLayer(active);
            int input=(int)swUserPreferenceToggle_e.swInputDimValOnCreate;
            bool prompt=app.GetUserPreferenceToggle(input);
            try {
                if(prompt)app.SetUserPreferenceToggle(input,false);
                dimension();
            } finally {
                if(prompt)app.SetUserPreferenceToggle(input,true);
                layers.IGetLayer(points).Visible=false;
            }
        }

        static void DrawLowerHousingDetails(SldWorks app,ModelDoc2 doc,DrawingDoc drawing,MathUtility math,ModelDoc2 source,
            View elevation,View plan,Parameters parameters,double width,double height,bool firstAngle,
            Func<string[],double,double,View> addView,string[] leftNames) {
            var spec=parameters.housing;
            var datum=parameters.assembly_layout;
            plan.AlignWithView((int)swAlignViewTypes_e.swAlignViewVerticalOrigin,elevation);
            var split=new[]{M(datum.low_center_x),0.0,M(datum.axis_height)};
            var section=CreateDrawingSection(doc,drawing,math,plan,split,1,width*.77,((double[])elevation.Position)[1],
                "A",swCreateSectionViewAtOptions_e.swCreateSectionView_NotAligned);
            section.Angle=Math.PI/2;
            doc.ForceRebuild3(false);
            var position=(double[])section.Position;
            double splitY=DrawingPoint(math,elevation,split)[1];
            section.Position=new[]{position[0],position[1]+splitY-DrawingPoint(math,section,split)[1]};
            doc.ForceRebuild3(false);
            if(Math.Abs(splitY-DrawingPoint(math,section,split)[1])>1e-6)
                throw new Exception(PluginLanguage.Text("下箱体 A–A 剖视未与主视图对齐。","The lower housing section could not be aligned with the front view."));
            WithCastingDimensionLayers(app,doc,drawing,()=>{
                DimensionLowerHousingElevation(doc,drawing,math,elevation,spec,datum);
                DimensionLowerHousingPlan(doc,drawing,math,plan,spec,datum);
                DimensionLowerHousingSection(doc,drawing,math,section,source,spec,datum);
                DrawLowerHousingOilPort(doc,drawing,math,source,spec.lower,width,height,firstAngle,addView,leftNames);
            });
        }

        static double[] HousingProfileBounds(HouseFeatureSpec feature) {
            var points=feature.curves.SelectMany(c=>new[]{c.start,c.mid,c.end}).Where(point=>point!=null).ToArray();
            return new[]{points.Min(p=>p[0]),points.Min(p=>p[1]),points.Max(p=>p[0]),points.Max(p=>p[1])};
        }

        static void DimensionLowerHousingElevation(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,
            HousingSpec spec,AssemblyDatum datum) {
            var features=spec.lower;var bounds=spec.expected_lower_bounds;var box=(double[])view.GetOutline();
            double z=datum.axis_height;
            Func<double,double,double[]> at=(x,h)=>CoverPoint(math,view,x,0,h);
            var flange=CoverFeature(features,"Split_Flange");
            var foot=CoverFeature(features,"Base_R");
            var relief=CoverFeature(features,"Bottom_Relief_Slot");
            var pad=CoverFeature(features,"Flange_Reinforcement");
            var high=at(datum.high_center_x,z);var low=at(datum.low_center_x,z);
            double row=box[3]+.009;
            CoverLinear(doc,drawing,math,view,high,low,true,row);
            CoverLinear(doc,drawing,math,view,low,at(bounds[3],z),true,row);
            CoverLinear(doc,drawing,math,view,at(bounds[3],bounds[2]),at(bounds[3],z),false,box[2]+.010);
            if(flange!=null)CoverLinear(doc,drawing,math,view,at(bounds[0],flange.origin[2]),at(bounds[0],z),false,box[0]-.008);
            if(pad!=null) {
                double x=HousingProfileBounds(pad)[0];
                CoverLinear(doc,drawing,math,view,at(x,pad.origin[2]),at(x,pad.origin[2]+pad.depth),false,box[0]-.008);
            }
            if(foot!=null) {
                var baseBounds=HousingProfileBounds(foot);
                CoverLinear(doc,drawing,math,view,at(baseBounds[0],bounds[2]),at(baseBounds[0],foot.origin[2]+foot.depth),
                    false,box[0]-.008);
                CoverLinear(doc,drawing,math,view,at(baseBounds[0],bounds[2]),at(baseBounds[2],bounds[2]),true,box[1]);
            }
            if(relief!=null) {
                var slot=HousingProfileBounds(relief);
                double floor=relief.origin[2]+relief.depth;
                CoverLinear(doc,drawing,math,view,at(slot[0],floor),at(slot[2],floor),true,box[1]+.007);
                CoverLinear(doc,drawing,math,view,at(slot[2],bounds[2]),at(slot[2],floor),false,at(slot[2]+7,0)[0]);
            }
            AddAssemblyCenterline(doc,drawing,math,view,CoverAxisLayer,box[0],high[1],box[2],high[1]);
            var circles=CoverCircles(view);
            var bores=HCenters(features,"High_Bearing_Bore").Concat(HCenters(features,"Low_Bearing_Bore"));
            foreach(var bore in bores) {
                var center=at(bore[0],bore[2]);
                double sign=bore[0]<datum.low_center_x?-1:1;
                AddAssemblyCenterline(doc,drawing,math,view,CoverAxisLayer,center[0],box[1]+.004,center[0],center[1]+.003);
                var arcs=circles.Where(c=>Math.Abs(c.Geometry[0]-M(bore[0]))<1e-6&&Math.Abs(c.Geometry[2]-M(bore[2]))<1e-6&&
                    Math.Abs(c.Geometry[4])>.99).OrderBy(c=>c.Geometry[6]).ToArray();
                var hole=arcs.FirstOrDefault(c=>Math.Abs(c.Geometry[6]-M(bore[3]))<1e-6);
                var outer=arcs.LastOrDefault(c=>c.Geometry[6]>M(bore[3])+1e-6);
                var diameter=CoverRoundDimension(doc,drawing,view,hole,center[0]+sign*.018,center[1]-.012,true);
                if(diameter!=null)diameter.SetSecondArrow(false,false);
                CoverRoundDimension(doc,drawing,view,outer,center[0]-sign*.020,center[1]-.020,false);
            }
            foreach(string side in new[]{"Left","Right"}) {
                var boss=HCenters(features,side+"_Side_Boss").FirstOrDefault();
                var feature=CoverFeature(features,side+"_Side_Boss");
                if(boss==null||feature==null)continue;
                double x=boss[0]+HCross(feature.u,feature.v)[0]*feature.depth;
                double station=side=="Left"?box[0]+.016:box[2]-.013;
                CoverLinear(doc,drawing,math,view,at(x,bounds[2]),at(x,boss[2]),false,station);
            }
            var ribs=features.Where(item=>HSource(item,"High_Boss_Rib_")||HSource(item,"Low_Boss_Rib_"))
                .GroupBy(item=>Math.Round(HousingProfileBounds(item)[0],6)).Select(group=>group.First());
            foreach(var rib in ribs) {
                var profile=HousingProfileBounds(rib);
                CoverLinear(doc,drawing,math,view,at(profile[0],rib.origin[2]+rib.depth),at(profile[2],rib.origin[2]+rib.depth),
                    true,at(0,rib.origin[2]+rib.depth*.48)[1]);
            }
        }

        static void DimensionLowerHousingPlan(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,
            HousingSpec spec,AssemblyDatum datum) {
            var features=spec.lower;var box=(double[])view.GetOutline();
            Func<double,double,double[]> at=(x,y)=>CoverPoint(math,view,x,y,datum.axis_height);
            var flange=CoverFeature(features,"Split_Flange");
            var cavity=CoverFeature(features,"Gear_Cavity");
            if(flange!=null) {
                var edges=HousingProfileBounds(flange);
                CoverLinear(doc,drawing,math,view,at(edges[0],edges[1]),at(edges[2],edges[1]),true,box[1]-.001);
                CoverLinear(doc,drawing,math,view,at(edges[2],edges[1]),at(edges[2],edges[3]),false,box[2]+.020);
            }
            if(cavity!=null) {
                var profile=HousingProfileBounds(cavity);
                double y=cavity.origin[1]-Math.Abs(cavity.depth);
                CoverLinear(doc,drawing,math,view,at(profile[0],y),at(profile[2],y),true,at(0,y+8)[1]);
            }
            var origin=at(0,0);
            AddAssemblyCenterline(doc,drawing,math,view,CoverAxisLayer,box[0],origin[1],box[2],origin[1]);
            var circles=CoverCircles(view).Where(c=>Math.Abs(c.Geometry[5])>.99).ToArray();
            var fasteners=HCenters(features,"Flange_Fastener_Hole_");
            var row=fasteners.Where(h=>h[1]>1e-6).OrderBy(h=>h[0]).ToArray();
            var ends=fasteners.Where(h=>Math.Abs(h[1])<1e-6).OrderBy(h=>h[0]).ToArray();
            if(row.Length>=2&&ends.Length>=2) {
                var first=row[0];var last=row.Last();
                var left=at(first[0],first[1]);var right=at(last[0],last[1]);
                double pitchLine=box[3]+.007;
                CoverLinear(doc,drawing,math,view,at(ends[0][0],0),left,true,pitchLine);
                CoverLinear(doc,drawing,math,view,left,right,true,pitchLine);
                CoverLinear(doc,drawing,math,view,right,at(ends.Last()[0],0),true,pitchLine);
                var opposite=fasteners.FirstOrDefault(h=>Math.Abs(h[0]-last[0])<1e-6&&h[1]<-1e-6);
                if(opposite!=null)CoverLinear(doc,drawing,math,view,at(opposite[0],opposite[1]),right,false,box[2]+.009);
                int count=fasteners.Count(h=>Math.Abs(h[3]-last[3])<1e-6);
                var hole=CoverHole(circles,ends[0][0],0,ends[0][3]);
                CoverRoundDimension(doc,drawing,view,hole,left[0]-.028,origin[1]+.010,true,count+" × <MOD-DIAM>");
            }
            foreach(var hole in fasteners)MarkCoverCenter(doc,drawing,math,view,at(hole[0],hole[1]),.005);
            var dowels=features.Where(f=>HSource(f,"Taper_Dowel_")&&f.axis!=null)
                .Select(f=>new[]{f.origin[0]+f.u[0]*f.axis[0],f.origin[1]+f.u[1]*f.axis[0]}).OrderBy(h=>h[0]).ToArray();
            foreach(var hole in dowels) {
                var center=at(hole[0],hole[1]);
                double station=hole[0]<0?box[0]-.007:box[2]+.029;
                CoverLinear(doc,drawing,math,view,at(hole[0],0),center,false,station);
                MarkCoverCenter(doc,drawing,math,view,center,.0035);
            }
            if(dowels.Length>0) {
                var hole=dowels.Last();var center=at(hole[0],hole[1]);
                CoverRoundDimension(doc,drawing,view,CoverHole(circles,hole[0],hole[1]),center[0]+.025,center[1]+.013,
                    true,dowels.Length+PluginLanguage.Text(" × 锥销孔 <MOD-DIAM>"," × Taper pin hole <MOD-DIAM>"));
            }
            if(flange!=null) {
                var corners=circles.Where(c=>Math.Abs(c.Geometry[2]-M(datum.axis_height))<1e-6&&c.Geometry[0]<0&&c.Geometry[1]<0)
                    .OrderByDescending(c=>c.Geometry[6]).ToArray();
                CoverRoundDimension(doc,drawing,view,corners.FirstOrDefault(),box[0]+.016,box[1]-.005,false);
            }
        }

        static void DimensionLowerHousingSection(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,
            ModelDoc2 source,HousingSpec spec,AssemblyDatum datum) {
            var features=spec.lower;var bounds=spec.expected_lower_bounds;var box=(double[])view.GetOutline();
            double x=datum.low_center_x,z=datum.axis_height;
            Func<double,double,double[]> at=(y,h)=>CoverPoint(math,view,x,y,h);
            var split=at(0,z);
            CoverLinear(doc,drawing,math,view,at(bounds[1],bounds[2]),at(bounds[4],bounds[2]),true,box[1]-.025);
            var cavity=CoverFeature(features,"Gear_Cavity");
            if(cavity!=null) {
                double floor=HousingProfileBounds(cavity)[1];
                double near=cavity.origin[1],far=near-Math.Abs(cavity.depth);
                CoverLinear(doc,drawing,math,view,at(far,floor),at(near,floor),true,box[1]-.010);
                CoverLinear(doc,drawing,math,view,at(0,floor),split,false,split[0]+.009);
                var wall=CoverFeature(features,"Center_Wall");
                if(wall!=null) {
                    var wallBounds=HousingProfileBounds(wall);
                    double y0=wall.origin[1]+wallBounds[1];
                    CoverLinear(doc,drawing,math,view,at(y0,floor+6),at(far,floor+6),true,box[1]-.004);
                }
            }
            var counterbores=features.Where(f=>HSource(f,"Low_Counterbore_")).OrderBy(f=>f.origin[1]).ToArray();
            if(counterbores.Length>=2) {
                var near=counterbores[0];var far=counterbores.Last();
                double outer=near.origin[1]-near.depth;
                CoverLinear(doc,drawing,math,view,at(outer,z),at(far.origin[1],z),true,box[1]-.018);
                CoverLinear(doc,drawing,math,view,at(outer,z),at(near.origin[1],z),true,box[3]+.004);
                var circle=near.curves.Where(curve=>curve.kind=="circle")
                    .OrderBy(curve=>Math.Abs(near.origin[0]+curve.center[0]-x)).FirstOrDefault();
                if(circle!=null)CoverLinear(doc,drawing,math,view,at(outer,z-circle.radius),at(outer,z),false,box[2]+.008);
            }
            var foot=CoverFeature(features,"Base_R");
            if(foot!=null)CoverLinear(doc,drawing,math,view,at(bounds[1],bounds[2]),at(bounds[1],foot.origin[2]+foot.depth),
                false,box[2]+.008);
            var drain=HCenters(features,"Right_M8_Major_Diameter").FirstOrDefault();
            if(drain!=null) {
                var edge=CoverCircles(view).FirstOrDefault(c=>Math.Abs(c.Geometry[3])>.99&&
                    Math.Abs(c.Geometry[1]-M(drain[1]))<1e-6&&Math.Abs(c.Geometry[2]-M(drain[2]))<1e-6&&
                    Math.Abs(c.Geometry[6]-M(drain[3]))<1e-6);
                var hole=at(drain[1],drain[2]);
                var dim=CoverRoundDimension(doc,drawing,view,edge,hole[0]-.021,hole[1]+.012,true);
                if(dim!=null) {
                    UseHousingThreadCallout(source,dim,"放油孔");
                }
            }
            AddAssemblyCenterline(doc,drawing,math,view,CoverAxisLayer,split[0],box[1],split[0],split[1]+.003);
        }

        static void DrawLowerHousingOilPort(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,ModelDoc2 source,
            HouseFeatureSpec[] features,double width,double height,bool firstAngle,Func<string[],double,double,View> addView,string[] leftNames) {
            var boss=HCenters(features,"Left_Side_Boss").FirstOrDefault();
            var aperture=HCenters(features,"Left_M20_Major_Diameter").FirstOrDefault();
            if(boss==null||aperture==null)return;
            double x=width*.77,y=height*(firstAngle?.365:.75);
            var view=addView(leftNames,x/width,y/height);
            view.UseSheetScale=1;
            doc.ForceRebuild3(false);
            var center=CoverPoint(math,view,boss[0],boss[1],boss[2]);
            var position=(double[])view.Position;
            view.Position=new[]{position[0]+x-center[0],position[1]+y-center[1]};
            doc.ForceRebuild3(false);
            center=CoverPoint(math,view,boss[0],boss[1],boss[2]);
            double rim=M(boss[3])*view.ScaleDecimal;
            if(!CropHousingDrawingView(doc,drawing,math,view,center,rim+.003,rim+.003))return;
            view.SetName2(PluginLanguage.Text("油标孔局部视图","Oil-level port detail"));
            var rings=CoverCircles(view).Where(c=>Math.Abs(c.Geometry[3])>.99&&
                Math.Abs(c.Geometry[1]-M(boss[1]))<1e-6&&Math.Abs(c.Geometry[2]-M(boss[2]))<1e-6).ToArray();
            var outer=rings.FirstOrDefault(c=>Math.Abs(c.Geometry[6]-M(boss[3]))<1e-6);
            var inner=rings.FirstOrDefault(c=>Math.Abs(c.Geometry[6]-M(aperture[3]))<1e-6);
            CoverRoundDimension(doc,drawing,view,outer,center[0]-.025,center[1]-.014,true);
            var thread=CoverRoundDimension(doc,drawing,view,inner,center[0]+.026,center[1]+.014,true);
            if(thread!=null)UseHousingThreadCallout(source,thread,"油位孔");
            MarkCoverCenter(doc,drawing,math,view,center,rim+.001);
            drawing.ActivateView(view.GetName2());
            doc.ClearSelection2(true);
            var label=doc.InsertNote(PluginLanguage.Text("油标孔局部视图","Oil-level port detail")) as Note;
            if(label!=null)((Annotation)label.GetAnnotation()).SetPosition2(center[0]-.010,center[1]+rim+.014,0);
        }

        static void UseHousingThreadCallout(ModelDoc2 source,DisplayDimension dimension,string port) {
            string raw,callout;bool resolved,linked;
            source.Extension.CustomPropertyManager[""].Get6(port+"螺纹规格",false,out raw,out callout,out resolved,out linked);
            if(String.IsNullOrWhiteSpace(callout))return;
            dimension.ShowDimensionValue=false;
            dimension.SetText((int)swDimensionTextParts_e.swDimensionTextPrefix,callout);
        }

        static DisplayDimension CoverLinear(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,
            double[] a,double[] b,bool horizontal,double dimStation) {
            int axis=horizontal?0:1;
            if(Math.Abs(a[axis]-b[axis])<1e-7)return null;
            var dimension=AddEnvelopeReferenceDimension(doc,drawing,math,view,new[]{a,b},
                horizontal?(a[0]+b[0])/2:dimStation,horizontal?dimStation:(a[1]+b[1])/2,horizontal,CoverDimensionLayer,
                view.Type==(int)swDrawingViewTypes_e.swDrawingAuxiliaryView);
            if(dimension==null)throw new Exception(PluginLanguage.Text("无法放置箱体尺寸。","Could not place a housing dimension.")+
                " "+view.GetName2()+" "+String.Join(",",a.Take(2))+" / "+String.Join(",",b.Take(2)));
            return dimension;
        }

        static DisplayDimension CoverRoundDimension(ModelDoc2 doc,DrawingDoc drawing,View view,CoverCircle circle,
            double x,double y,bool diameter,string prefix=null) {
            if(circle==null)return null;
            doc.ClearSelection2(true);
            drawing.ActivateView(view.GetName2());
            DisplayDimension dimension=null;
            if(view.SelectEntity(circle.Edge,false)) {
                dimension=(diameter?doc.AddDiameterDimension2(x,y,0):doc.AddRadialDimension2(x,y,0)) as DisplayDimension;
                if(dimension!=null&&prefix!=null)
                    dimension.SetText((int)swDimensionTextParts_e.swDimensionTextPrefix,prefix);
            }
            doc.ClearSelection2(true);
            return dimension;
        }

        static double[] CoverPoint(MathUtility math,View view,double x,double y,double z) {
            return DrawingPoint(math,view,new[]{M(x),M(y),M(z)});
        }

        static HouseFeatureSpec CoverFeature(HouseFeatureSpec[] features,string prefix) {
            return features.FirstOrDefault(item=>HSource(item,prefix));
        }

        static void DimensionCoverElevation(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,Parameters parameters) {
            var features=parameters.housing.upper;
            var bounds=parameters.housing.expected_upper_bounds;
            var datum=parameters.assembly_layout;
            var box=(double[])view.GetOutline();
            Func<double,double,double[]> at=(x,z)=>CoverPoint(math,view,x,bounds[1],z);
            var high=at(datum.high_center_x,0);var low=at(datum.low_center_x,0);
            var left=at(bounds[0],0);var right=at(bounds[3],0);
            var flange=CoverFeature(features,"Split_Flange");
            if(flange!=null)CoverLinear(doc,drawing,math,view,left,at(bounds[0],flange.depth),false,box[0]-.008);
            var pad=CoverFeature(features,"Flange_Reinforcement");
            if(pad!=null)CoverLinear(doc,drawing,math,view,at(bounds[0]+12,pad.origin[2]),
                at(bounds[0]+12,pad.origin[2]+pad.depth),false,box[0]-.008);
            CoverLinear(doc,drawing,math,view,left,high,true,box[1]-.015);
            CoverLinear(doc,drawing,math,view,high,low,true,box[1]-.015);
            CoverLinear(doc,drawing,math,view,right,at(datum.low_center_x,bounds[5]),false,box[2]+.009);
            AddAssemblyCenterline(doc,drawing,math,view,CoverAxisLayer,left[0]-.005,high[1],right[0]+.005,high[1]);
            var arcs=CoverCircles(view);
            var bores=HCenters(features,"High_Bearing_Bore").Concat(HCenters(features,"Low_Bearing_Bore")).ToArray();
            foreach(var bore in bores) {
                double[] center=at(bore[0],0);
                double xSign=bore[0]==datum.high_center_x?-1:1;
                AddAssemblyCenterline(doc,drawing,math,view,CoverAxisLayer,center[0],center[1]-.006,center[0],box[3]-.007);
                var concentric=arcs.Where(arc=>Math.Abs(arc.Geometry[0]-M(bore[0]))<1e-6&&Math.Abs(arc.Geometry[2])<1e-6&&
                    Math.Abs(arc.Geometry[4])>.99&&arc.Geometry[6]>=M(bore[3])-1e-6)
                    .GroupBy(arc=>Math.Round(arc.Geometry[6],6)).Select(group=>group.First()).OrderBy(arc=>arc.Geometry[6]).ToArray();
                foreach(var arc in concentric) {
                    double radius=arc.Geometry[6]*view.ScaleDecimal;
                    bool boreEdge=Math.Abs(arc.Geometry[6]-M(bore[3]))<1e-6;
                    double x=center[0]+radius*xSign*(boreEdge?.32:.74);
                    double y=center[1]+radius*(boreEdge?.90:.53);
                    var dimension=CoverRoundDimension(doc,drawing,view,arc,x,y,boreEdge);
                    if(boreEdge&&dimension!=null)dimension.SetSecondArrow(false,false);
                }
            }
        }

        static void DimensionCoverPlan(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,Parameters parameters) {
            var features=parameters.housing.upper;
            var bounds=parameters.housing.expected_upper_bounds;
            var box=(double[])view.GetOutline();
            Func<double,double,double[]> at=(x,y)=>CoverPoint(math,view,x,y,0);
            var flange=CoverFeature(features,"Split_Flange");
            if(flange==null)return;
            var outline=flange.curves.Where(curve=>curve.kind=="line").SelectMany(curve=>new[]{curve.start,curve.end}).ToArray();
            double front=outline.Max(p=>p[1]),rear=outline.Min(p=>p[1]);
            CoverLinear(doc,drawing,math,view,at(bounds[0],front),at(bounds[3],front),true,box[3]+.015);
            var shell=CoverFeature(features,"Outer_Tangent_Arc_Shell");
            if(shell!=null)CoverLinear(doc,drawing,math,view,at(0,shell.origin[1]-shell.depth),
                at(0,shell.origin[1]),false,at(8,0)[0]);
            var origin=at(0,0);
            AddAssemblyCenterline(doc,drawing,math,view,CoverAxisLayer,box[0]-.003,origin[1],box[2]+.003,origin[1]);
            var circles=CoverCircles(view).Where(c=>Math.Abs(c.Geometry[5])>.99).ToArray();
            CoverRoundDimension(doc,drawing,view,circles.Where(c=>c.Geometry[0]>M(bounds[3]*.70)&&
                c.Geometry[1]<0&&Math.Abs(c.Geometry[2]-M(flange.depth))<1e-6)
                .OrderByDescending(c=>c.Geometry[6]).FirstOrDefault(),box[2]-.027,box[1]-.006,false);
            var fasteners=HCenters(features,"Flange_Fastener_Hole_").ToArray();
            var upper=fasteners.Where(h=>h[1]>1e-6).OrderBy(h=>h[0]).ToArray();
            var centerRow=fasteners.Where(h=>Math.Abs(h[1])<1e-6).OrderBy(h=>h[0]).ToArray();
            if(upper.Length>=2&&centerRow.Length>=2) {
                var topLeft=at(upper[0][0],upper[0][1]);var topRight=at(upper.Last()[0],upper.Last()[1]);
                var midLeft=at(centerRow[0][0],centerRow[0][1]);var midRight=at(centerRow.Last()[0],centerRow.Last()[1]);
                CoverLinear(doc,drawing,math,view,midLeft,topLeft,true,box[3]+.006);
                CoverLinear(doc,drawing,math,view,topLeft,topRight,true,box[3]+.006);
                CoverLinear(doc,drawing,math,view,topRight,midRight,true,box[3]+.006);
                var bottom=fasteners.OrderBy(h=>Math.Abs(h[0]-upper.Last()[0])).ThenBy(h=>h[1]).First();
                CoverLinear(doc,drawing,math,view,topRight,at(bottom[0],bottom[1]),false,box[2]+.009);
                var extreme=at(bounds[0],rear);
                CoverLinear(doc,drawing,math,view,extreme,midLeft,true,box[1]-.009);
                CoverLinear(doc,drawing,math,view,at(parameters.assembly_layout.low_center_x,0),topRight,true,box[1]-.009);
                var target=upper.Last();
                var hole=CoverHole(circles,target[0],target[1],target[3]);
                int matching=fasteners.Count(h=>Math.Abs(h[3]-target[3])<1e-6);
                CoverRoundDimension(doc,drawing,view,hole,box[2]+.018,topRight[1]+.005,true,
                    matching.ToString()+" × <MOD-DIAM>");
                var leftHole=fasteners.Where(h=>h[1]<0).OrderBy(h=>h[0]).FirstOrDefault();
                if(leftHole!=null) {
                    var padArc=circles.Where(c=>Math.Abs(c.Geometry[0]-M(leftHole[0]))<1e-6&&
                        Math.Abs(c.Geometry[1]-M(leftHole[1]))<1e-6&&c.Geometry[6]>M(leftHole[3]))
                        .OrderByDescending(c=>c.Geometry[6]).FirstOrDefault();
                    var center=at(leftHole[0],leftHole[1]);
                    CoverRoundDimension(doc,drawing,view,padArc,center[0]-.018,center[1]-.012,false);
                }
                foreach(var center in fasteners.Select(h=>at(h[0],h[1])))
                    MarkCoverCenter(doc,drawing,math,view,center,.005);
            }
            var rib=CoverFeature(features,"High_Bearing_Cheek_Rib_");
            if(rib!=null) {
                double frontEdge=rib.curves.SelectMany(c=>new[]{c.start[0],c.end[0]}).OrderByDescending(y=>Math.Abs(y)).First();
                var a=at(rib.origin[0],frontEdge);
                var b=at(rib.origin[0]+HCross(rib.u,rib.v)[0]*rib.depth,frontEdge);
                double row=frontEdge<0?box[1]-.003:box[3]-.016;
                CoverLinear(doc,drawing,math,view,a,b,true,row);
            }
            var dowels=features.Where(f=>HSource(f,"Taper_Dowel_")&&f.axis!=null)
                .Select(f=>new[]{f.origin[0]+f.u[0]*f.axis[0],f.origin[1]+f.u[1]*f.axis[0]}).OrderBy(h=>h[0]).ToArray();
            for(int i=0;i<dowels.Length;i++) {
                var center=at(dowels[i][0],dowels[i][1]);double offset=i==0?-.008:.018;
                CoverLinear(doc,drawing,math,view,at(dowels[i][0],0),center,false,(i==0?box[0]:box[2])+offset);
                MarkCoverCenter(doc,drawing,math,view,center,.0035);
            }
            if(dowels.Length>0) {
                var first=dowels[0];var center=at(first[0],first[1]);
                CoverRoundDimension(doc,drawing,view,CoverHole(circles,first[0],first[1]),center[0]+.039,box[1]-.016,true,
                    dowels.Length+PluginLanguage.Text(" × 锥销孔 <MOD-DIAM>"," × Taper pin hole <MOD-DIAM>"));
            }
            var vent=HCenters(features,"Vent_Raised_Seat").FirstOrDefault();
            if(vent!=null)MarkCoverCenter(doc,drawing,math,view,at(vent[0],vent[1]),M(vent[3])*view.ScaleDecimal+.004);
        }

        static CoverCircle CoverHole(IEnumerable<CoverCircle> circles,double x,double y,double radius=0) {
            return circles.Where(c=>Math.Abs(c.Geometry[0]-M(x))<1e-6&&Math.Abs(c.Geometry[1]-M(y))<1e-6&&
                (radius==0||Math.Abs(c.Geometry[6]-M(radius))<1e-6)).OrderByDescending(c=>c.Geometry[2]).FirstOrDefault();
        }

        static void MarkCoverCenter(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,double[] center,double span) {
            AddAssemblyCenterline(doc,drawing,math,view,CoverAxisLayer,center[0]-span,center[1],center[0]+span,center[1]);
            AddAssemblyCenterline(doc,drawing,math,view,CoverAxisLayer,center[0],center[1]-span,center[0],center[1]+span);
        }

        static void DimensionCoverSection(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,ModelDoc2 source,
            HouseFeatureSpec[] features,double x) {
            Func<double,double,double[]> at=(y,z)=>CoverPoint(math,view,x,y,z);
            var bounds=(double[])view.GetOutline();
            var bridge=CoverFeature(features,"Upper_Bearing_Bridge");
            var inner=CoverFeature(features,"Inner_Tangent_Arc_Cavity");
            if(bridge!=null)CoverLinear(doc,drawing,math,view,at(bridge.origin[1]-bridge.depth,0),at(bridge.origin[1],0),true,bounds[1]-.022);
            if(inner!=null)CoverLinear(doc,drawing,math,view,at(inner.origin[1]-inner.depth,0),at(inner.origin[1],0),true,bounds[1]-.006);
            var recesses=features.Where(f=>HSource(f,"Low_Counterbore_"))
                .OrderBy(f=>f.origin[1]).ToArray();
            if(recesses.Length>=2) {
                var left=recesses[0];var right=recesses.Last();
                double leftEnd=left.origin[1]-left.depth,rightEnd=right.origin[1]-right.depth;
                CoverLinear(doc,drawing,math,view,at(leftEnd,0),at(right.origin[1],0),true,bounds[1]-.014);
                CoverLinear(doc,drawing,math,view,at(rightEnd,0),at(right.origin[1],0),true,bounds[1]-.006);
            }
            var shell=CoverFeature(features,"Outer_Tangent_Arc_Shell");
            if(shell!=null&&inner!=null) {
                double roof=CoverSectionRoof(shell,x), cavity=CoverSectionRoof(inner,x);
                var vent=HCenters(features,"Vent_Raised_Seat").FirstOrDefault();
                double y=vent==null?0:(inner.origin[1]+vent[3])/2;
                if(roof>cavity)CoverLinear(doc,drawing,math,view,at(y,cavity),at(y,roof),false,bounds[2]+.008);
            }
            var ventHole=HCenters(features,"Vent_Through_Bore").FirstOrDefault();
            var ventSeat=CoverFeature(features,"Vent_Raised_Seat");
            if(ventSeat!=null&&ventHole!=null&&Math.Abs(x-ventHole[0])<1e-6) {
                double top=ventSeat.origin[2]+ventSeat.depth;
                var left=at(ventHole[1]-ventHole[3],top);var right=at(ventHole[1]+ventHole[3],top);
                var dimension=AddEnvelopeReferenceDimension(doc,drawing,math,view,new[]{left,right},
                    (left[0]+right[0])/2,bounds[3]+.005,true,CoverDimensionLayer);
                if(dimension!=null) {
                    string raw,callout;
                    bool resolved,linked;
                    source.Extension.CustomPropertyManager[""].Get6("通气孔螺纹规格",false,out raw,out callout,out resolved,out linked);
                    if(!String.IsNullOrWhiteSpace(callout))dimension.ShowDimensionValue=false;
                    dimension.SetText((int)swDimensionTextParts_e.swDimensionTextPrefix,
                        String.IsNullOrWhiteSpace(callout)?"<MOD-DIAM>":callout);
                }
            }
            var axis=at(0,0);
            AddAssemblyCenterline(doc,drawing,math,view,CoverAxisLayer,axis[0],axis[1]-.003,axis[0],bounds[3]+.002);
        }

        static double CoverSectionRoof(HouseFeatureSpec feature,double station) {
            var curve=feature.curves.FirstOrDefault(c=>c.kind=="arc"&&station>=Math.Min(c.start[0],c.end[0])&&
                station<=Math.Max(c.start[0],c.end[0]));
            if(curve==null)return 0;
            var a=curve.start;var b=curve.mid;var c1=curve.end;
            double abx=b[0]-a[0],aby=b[1]-a[1],acx=c1[0]-a[0],acy=c1[1]-a[1];
            double divisor=2*(abx*acy-aby*acx);
            if(Math.Abs(divisor)<1e-9)return 0;
            double ab=abx*abx+aby*aby,ac=acx*acx+acy*acy;
            double cx=(acy*ab-aby*ac)/divisor,cy=(abx*ac-acx*ab)/divisor;
            double delta=station-a[0]-cx;
            return feature.origin[2]+a[1]+cy+Math.Sqrt(Math.Max(0,cx*cx+cy*cy-delta*delta));
        }

        static void DimensionCoverInspection(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View elevation,View plan,
            HouseFeatureSpec[] features,double width,double height,bool firstAngle) {
            var pad=CoverFeature(features,"Inspection_Raised_Pad");
            var opening=CoverFeature(features,"Inspection_Aperture");
            var screws=HCenters(features,"Inspection_Screw_Hole_");
            if(pad==null||opening==null||screws.Count<4)return;
            var normal=HCross(pad.u,pad.v);
            var face=pad.origin.Select((value,index)=>value+normal[index]*pad.depth).ToArray();
            var limits=pad.curves.Where(c=>c.kind=="line").SelectMany(c=>new[]{c.start,c.end}).ToArray();
            double left=limits.Min(p=>p[0]),right=limits.Max(p=>p[0]),bottom=limits.Min(p=>p[1]),top=limits.Max(p=>p[1]);
            Func<double,double,double[]> onPad=(u,v)=>face.Select((point,index)=>point+u*pad.u[index]+v*pad.v[index]).ToArray();
            var slot=opening.curves.Where(c=>c.kind=="line").SelectMany(c=>new[]{c.start,c.end}).ToArray();
            double bottomOpening=slot.Min(p=>p[1]),topOpening=slot.Max(p=>p[1]);
            View detail=CreateCoverInspectionView(doc,drawing,math,elevation,pad,face,left,right,bottom,top,width,height,firstAngle);
            View view=detail??plan;
            Func<double[],double[]> project=point=>CoverPoint(math,view,point[0],point[1],point[2]);
            Func<double,double,double[]> at=(u,v)=>project(onPad(u,v));
            var pointLeft=at(left,0);var pointRight=at(right,0);
            double slotLeft=slot.Min(p=>p[0]),slotRight=slot.Max(p=>p[0]);
            double screwLeft=screws.Min(p=>HDot(p.Take(3).Select((value,index)=>value-face[index]).ToArray(),pad.u));
            double screwRight=screws.Max(p=>HDot(p.Take(3).Select((value,index)=>value-face[index]).ToArray(),pad.u));
            double screwBottom=screws.Min(p=>p[1]),screwTop=screws.Max(p=>p[1]);
            double leftOfView=Math.Min(pointLeft[0],pointRight[0]),rightOfView=Math.Max(pointLeft[0],pointRight[0]);
            CoverLinear(doc,drawing,math,view,at(left,bottom),at(left,top),false,leftOfView-.010);
            CoverLinear(doc,drawing,math,view,at(slotRight,bottomOpening),at(slotRight,topOpening),false,rightOfView+.007);
            CoverLinear(doc,drawing,math,view,at(left,screwBottom),at(left,screwTop),false,leftOfView-.004);
            if(detail==null)return;
            double below=at(0,bottom)[1]-.009,above=at(0,top)[1]+.007;
            CoverLinear(doc,drawing,math,view,at(left,bottom),at(right,bottom),true,below);
            CoverLinear(doc,drawing,math,view,at(screwLeft,screwTop),at(screwRight,screwTop),true,above);
            CoverLinear(doc,drawing,math,view,at(slotLeft,bottomOpening),at(slotRight,bottomOpening),true,at(0,bottomOpening)[1]-.004);
            var holes=CoverCircles(view).Where(c=>Math.Abs(HDot(c.Geometry.Skip(3).Take(3).ToArray(),normal))>.99&&
                Math.Abs(c.Geometry[6]-M(screws[0][3]))<1e-6).ToArray();
            var nearest=holes.OrderBy(c=>Math.Abs(DrawingPoint(math,view,c.Geometry.Take(3).ToArray())[0]-rightOfView)).FirstOrDefault();
            CoverRoundDimension(doc,drawing,view,nearest,rightOfView+.005,above+.004,true,screws.Count+" × <MOD-DIAM>");
        }

        static View CreateCoverInspectionView(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View elevation,HouseFeatureSpec pad,
            double[] face,double left,double right,double bottom,double top,double width,double height,bool firstAngle) {
            var normal=HCross(pad.u,pad.v);
            var edge=VisibleAssemblyEntities<Edge>(elevation,null,swViewEntityType_e.swViewEntityType_Edge).FirstOrDefault(candidate=>{
                var curve=candidate.IGetCurve();
                if(curve==null||!curve.IsLine())return false;
                var v1=candidate.GetStartVertex() as Vertex;var v2=candidate.GetEndVertex() as Vertex;
                if(v1==null||v2==null)return false;
                var a=((double[])v1.GetPoint()).Select((point,index)=>point-M(face[index])).ToArray();
                var b=((double[])v2.GetPoint()).Select((point,index)=>point-M(face[index])).ToArray();
                double distance=Math.Abs(HDot(a,pad.u)-HDot(b,pad.u));
                return Math.Abs(HDot(a,normal))<1e-6&&Math.Abs(HDot(b,normal))<1e-6&&
                    Math.Abs(HDot(a,pad.v)-HDot(b,pad.v))<1e-6&&distance>M((right-left)*.6);
            });
            if(edge==null)return null;
            doc.ClearSelection2(true);
            drawing.ActivateView(elevation.GetName2());
            if(!elevation.SelectEntity(edge,false))return null;
            double x=width*.77,y=height*(firstAngle?.35:.76);
            var view=drawing.ICreateAuxiliaryViewAt2(x,y,0,true,"B",true,false);
            if(view==null)return null;
            doc.ClearSelection2(true);
            doc.ForceRebuild3(false);
            var start=CoverPoint(math,view,face[0],face[1],face[2]);
            var end=CoverPoint(math,view,face[0]+pad.u[0],face[1]+pad.u[1],face[2]+pad.u[2]);
            view.Angle-=Math.Atan2(end[1]-start[1],end[0]-start[0]);
            doc.ForceRebuild3(false);
            var center=CoverPoint(math,view,face[0],face[1],face[2]);
            var position=(double[])view.Position;
            view.Position=new[]{position[0]+x-center[0],position[1]+y-center[1]};
            doc.ForceRebuild3(false);
            center=CoverPoint(math,view,face[0],face[1],face[2]);
            double halfWidth=M((right-left)/2)*view.ScaleDecimal+.002,halfHeight=M((top-bottom)/2)*view.ScaleDecimal+.002;
            if(!CropHousingDrawingView(doc,drawing,math,view,center,halfWidth,halfHeight))return null;
            view.SetName2(PluginLanguage.Text("检查口向视图 B","Inspection auxiliary view B"));
            return view;
        }

        static bool CropHousingDrawingView(ModelDoc2 doc,DrawingDoc drawing,MathUtility math,View view,double[] center,
            double halfWidth,double halfHeight) {
            var transform=((Sketch)view.GetSketch()).ModelToSketchTransform;
            var a1=DrawingSketchPoint(math,transform,center[0]-halfWidth,center[1]-halfHeight);
            var a2=DrawingSketchPoint(math,transform,center[0]+halfWidth,center[1]+halfHeight);
            drawing.ActivateView(view.GetName2());
            doc.SketchManager.CreateCornerRectangle(a1[0],a1[1],0,a2[0],a2[1],0);
            int crop=view.Crop2(true,false,5);
            doc.ClearSelection2(true);
            if(crop!=(int)swCropViewErrors_e.swCropViewErrors_NoError) {
                if(doc.Extension.SelectByID2(view.GetName2(),"DRAWINGVIEW",0,0,0,false,0,null,0))
                    doc.Extension.DeleteSelection2(0);
                return false;
            }
            doc.ForceRebuild3(false);
            return true;
        }

        static string DrawingDimensions(Parameters p,string stem,bool assembly) {
            Func<double,string> size=value=>value.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture);
            if(p.schema_version==5)return TwoStageDrawingDimensions(p.two_stage,stem,assembly,size);
            var datum=p.assembly_layout;
            if(assembly)
                return datum==null?"":PluginLanguage.Text("装配基准（mm）\n中心距 ","Assembly layout (mm)\nCenter distance ")+size(Math.Abs(datum.high_center_x-datum.low_center_x))+
                    PluginLanguage.Text("    轴线高 ","    Shaft center height ")+size(datum.axis_height);
            return "";
        }
        static IEnumerable<string> TwoStageDrawingParts(TwoStageSpec spec) {
            foreach(var shaft in spec.shafts)yield return shaft.name+"_shaft";
            foreach(string name in new[]{"high_wheel","low_pinion","low_wheel","housing","cover"})yield return name;
            foreach(var shaft in spec.shafts)foreach(string side in new[]{"front","rear"})
                yield return shaft.name+"_"+side+"_end_cover";
            foreach(var key in TKeys(spec))yield return key.name;
            if(spec.hardware_version==2) {
                yield return "two_inspection_plate";
                yield return "two_inspection_gasket";
            }
        }

        static string TwoStageDrawingDimensions(TwoStageSpec spec,string stem,bool assembly,Func<double,string> size) {
            double highDistance=Math.Abs(TShaft(spec,"input").center_x-TShaft(spec,"intermediate").center_x);
            double lowDistance=Math.Abs(TShaft(spec,"intermediate").center_x-TShaft(spec,"output").center_x);
            var housing=spec.housing;
            if(assembly||stem=="cover")
                return (assembly?PluginLanguage.Text("装配基准（mm）","Assembly layout (mm)"):PluginLanguage.Text("箱体接口（mm）","Housing interfaces (mm)"))+
                    PluginLanguage.Text("\n高速级中心距 ","\nHigh-stage center distance ")+size(highDistance)+PluginLanguage.Text("    低速级中心距 ","    Low-stage center distance ")+size(lowDistance)+
                    PluginLanguage.Text("\n轴线高 ","\nShaft center height ")+size(housing.axis_height)+PluginLanguage.Text("    箱体基准跨度 ","    Housing reference width ")+size(housing.y_max-housing.y_min);

            var shaft=spec.shafts.FirstOrDefault(s=>s.name+"_shaft"==stem);
            if(shaft!=null) {
                var sections=shaft.sections.Select(section=>section.kind=="gear"?PluginLanguage.Text("齿宽 ","Face width ")+size(section.length):
                    "Ø"+size(section.diameter)+" × "+size(section.length)).ToArray();
                var rows=new List<string>{PluginLanguage.Text("轴段尺寸（直径 × 长度，mm）","Shaft segments (diameter × length, mm)")};
                for(int i=0;i<sections.Length;i+=4)rows.Add(String.Join(" / ",sections.Skip(i).Take(4)));
                var keys=shaft.keyways??new Keyway[0];
                if(keys.Length>0)rows.Add(PluginLanguage.Text("键槽（宽 × 长） ","Keyways (width × length) ")+String.Join(" / ",keys.Select(k=>size(k.width)+" × "+size(k.length))));
                if(shaft.name=="input")rows.Add(PluginLanguage.Text("高速小齿轮  齿数 ","High-stage pinion teeth ")+spec.high_pair.pinion_teeth+PluginLanguage.Text("    模数 ","    Module ")+size(spec.high_pair.module)+
                    PluginLanguage.Text("    压力角 ","    Pressure angle ")+size(spec.high_pair.pressure_angle)+"°");
                return String.Join("\n",rows);
            }

            if(stem=="high_wheel"||stem=="low_wheel"||stem=="low_pinion") {
                var pair=stem=="high_wheel"?spec.high_pair:spec.low_pair;
                bool pinion=stem=="low_pinion";
                double helix=stem=="high_wheel"?-pair.helix_angle*TShaft(spec,"input").axis_direction:pinion?pair.helix_angle:-pair.helix_angle;
                return PluginLanguage.Text("齿轮参数\n齿数 ","Gear data\nTeeth ")+(pinion?pair.pinion_teeth:pair.wheel_teeth)+PluginLanguage.Text("    模数 ","    Module ")+size(pair.module)+
                    PluginLanguage.Text("    压力角 ","    Pressure angle ")+size(pair.pressure_angle)+"°"+
                    PluginLanguage.Text("\n螺旋角 ","\nHelix angle ")+size(helix)+PluginLanguage.Text("°    齿宽 ","°    Face width ")+size(pinion?pair.pinion_width:pair.wheel_width)+
                    PluginLanguage.Text("    轴孔 Ø","    Bore Ø")+size(pinion?pair.pinion_bore:pair.wheel_bore)+
                    PluginLanguage.Text("\n键槽宽 ","\nKeyway width ")+size(pinion?pair.pinion_key_width:pair.wheel_key_width)+
                    PluginLanguage.Text("    槽深 ","    Slot depth ")+size(pinion?pair.pinion_key_depth:pair.wheel_key_depth);
            }
            foreach(var owner in spec.shafts)foreach(bool front in new[]{true,false}) {
                if(stem!=owner.name+(front?"_front_end_cover":"_rear_end_cover"))continue;
                var bearing=TBearing(spec,owner.name);
                double thickness=spec.end_cover_thickness;
                double station=((front?housing.y_min:housing.y_max)-owner.origin_y)/owner.axis_direction;
                double outside=station+(front?-thickness:thickness)/owner.axis_direction;
                double diameter=TEndCoverShaftDiameter(owner,station,outside);
                return PluginLanguage.Text("端盖关键尺寸（mm）\n外径 Ø","End cover dimensions (mm)\nOuter diameter Ø")+size(bearing.outer_diameter+16)+PluginLanguage.Text("    总厚 ","    Overall thickness ")+size(thickness)+
                    (diameter>0?PluginLanguage.Text("    通孔 Ø","    Through bore Ø")+size(diameter+1):PluginLanguage.Text("    定位台阶 Ø","    Pilot diameter Ø")+size(bearing.outer_diameter+8));
            }

            var key=TKeys(spec).FirstOrDefault(k=>k.name==stem);
            return key==null?"":PluginLanguage.Text("平键尺寸（mm）\n长 ","Key dimensions (mm)\nLength ")+size(key.length)+PluginLanguage.Text("    宽 ","    Width ")+size(key.width)+PluginLanguage.Text("    高 ","    Height ")+size(key.height);
        }

        static void SaveDrawingCopy(ModelDoc2 doc,string path) {
            int errors=0,warnings=0;
            if(!doc.Extension.SaveAs(path,0,(int)swSaveAsOptions_e.swSaveAsOptions_Silent,null,ref errors,ref warnings)||
                errors!=0||!File.Exists(path))
                throw new Exception(PluginLanguage.Text("保存失败 ","Could not save ")+Path.GetFileName(path)+PluginLanguage.Text("，代码 ",". Code")+errors);
        }
    }
}
