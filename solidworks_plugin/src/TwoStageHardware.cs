using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;

namespace ReducerSW {
    public static partial class Generator {
        const double TEndFlangeHeight=35;
        const double TEndCoverTapDepth=24;
        internal static int TEndCoverScrewLength(double thickness) {
            foreach(int length in new[]{20,25,30,35,40,45,50,55,60,65,70,75,80}
                .OrderBy(length=>Math.Abs(length-thickness-22)))
                if(length-thickness-TJoint>=12 && length-thickness<=TEndCoverTapDepth) return length;
            throw new ArgumentException("端盖厚度超出当前 M6 螺钉长度与有效旋入深度范围。");
        }
        static string TEndCoverScrewName(TwoStageSpec spec) {
            return "two_socket_screw_m6x"+TEndCoverScrewLength(spec.end_cover_thickness);
        }
        // GB reference assembly: 8 M8x80 + 2 M8x30, 10 nuts, 20 washers,
        // 28 M6x30 end-cover screws, 4 M5x10 inspection screws, two pins,
        // and one M12x25 drain screw with its seal. All stations follow the
        // parametric housing and bearing centers rather than source transforms.
        sealed class TFlangeSite { public string name; public double x,y; public bool longBolt; }
        static List<TFlangeSite> TFlangeSites(TwoStageSpec spec) {
            var h=spec.housing;double output=TShaft(spec,"output").center_x;
            double middle=TShaft(spec,"intermediate").center_x,input=TShaft(spec,"input").center_x;
            double ro=TSeatRadius(TBearing(spec,"output")),rm=TSeatRadius(TBearing(spec,"intermediate")),ri=TSeatRadius(TBearing(spec,"input"));
            var xs=new[]{output-ro-16,(output+ro+middle-rm)/2,(middle+rm+input-ri)/2,input+ri+12};
            var sites=new List<TFlangeSite>();int index=0;
            foreach(double y in new[]{h.y_min+15.5,h.y_max-15.5})foreach(double x in xs)
                sites.Add(new TFlangeSite{name="flange_"+(++index),x=x,y=y,longBolt=true});
            sites.Add(new TFlangeSite{name="flange_9",x=h.x_min-11.7,y=(h.y_min+h.y_max)/2-42.9,longBolt=false});
            sites.Add(new TFlangeSite{name="flange_10",x=h.x_min-11.7,y=(h.y_min+h.y_max)/2+Math.Max(48,TDipSeat(spec)[1]-(h.y_min+h.y_max)/2+22),longBolt=false});
            return sites;
        }
        static double[][] TPinSites(TwoStageSpec spec) {
            var h=spec.housing;double mid=(h.y_min+h.y_max)/2;
            return new[]{new[]{h.x_min-11.7,h.y_max-18},new[]{h.x_max+11.7,mid+42.9}};
        }
        const int TCastingRevision=3;
        // Shared by the roof, gasket, cover and all four screw placements.
        sealed class THatch {
            public readonly double x=58.5,y=45.5,dx=53.625,dy=40.625,openingX=42,openingY=30,plate=2.6,seal=1,radius=3.25;
            public double stack {get{return seal+plate;}}
            public double[][] Holes(double cx,double cy) {
                return (from u in new[]{-dx,dx} from v in new[]{-dy,dy} select new[]{cx+u,cy+v}).ToArray();
            }
            public HouseFeatureSpec Opening(string name,double z,double depth,double cx,double cy) {
                return TRoundBox(name,"cut",z,depth,cx-openingX,cy-openingY,cx+openingX,cy+openingY,6);
            }
        }
        static double[] TInspectionCenter(TwoStageSpec spec) {
            var h=spec.housing;
            return new[]{(TShaft(spec,"output").center_x+TShaft(spec,"intermediate").center_x)/2,
                (h.y_min+h.y_max)/2};
        }
        static List<double[]> TCoverHoles(TwoStageBearingSet bearing) {
            double r=bearing.outer_diameter/2+(bearing.name=="input"?7.25:bearing.name=="intermediate"?6.05:8.6);int n=bearing.name=="output"?6:4;
            var result=new List<double[]>();
            for(int i=0;i<n;i++) {
                double angle=2*Math.PI*(i+.5)/n;
                result.Add(new[]{r*Math.Cos(angle),r*Math.Sin(angle)});
            }
            return result;
        }
        static HouseFeatureSpec TCircles(string name,double[] origin,double[] u,double[] v,double depth,
            IEnumerable<double[]> centers,double radius) {
            return new HouseFeatureSpec{name=name,kind="cut",origin=origin,u=u,v=v,depth=depth,
                curves=centers.Select(c=>new HouseCurve{kind="circle",center=new[]{c[0],c[1]},radius=radius}).ToArray()};
        }
        static void TAppendHardwareHousingFeatures(TwoStageSpec spec,List<HouseFeatureSpec> lower,List<HouseFeatureSpec> upper) {
            var h=spec.housing;
            foreach(bool longBolt in new[]{true,false}) {
                var points=TFlangeSites(spec).Where(s=>s.longBolt==longBolt).Select(s=>new[]{s.x,s.y}).ToArray();
                string label=longBolt?"Long":"Short";double thickness=longBolt?TEndFlangeHeight:10;
                lower.Add(TCircles(label+"_Lower_M8_Holes",new[]{0.0,0.0,h.axis_height},new[]{1.0,0,0},new[]{0.0,1,0},-thickness,points,4.5));
                upper.Add(TCircles(label+"_Upper_M8_Holes",new[]{0.0,0.0,thickness},new[]{1.0,0,0},new[]{0.0,1,0},-thickness,points,4.5));
            }
            var pins=TPinSites(spec);
            lower.Add(TCircles("Lower_Pin_Holes",new[]{0.0,0.0,h.axis_height},new[]{1.0,0,0},new[]{0.0,1,0},-10,pins,3.65));
            upper.Add(TCircles("Upper_Pin_Holes",new[]{0.0,0.0,10.0},new[]{1.0,0,0},new[]{0.0,1,0},-10,pins,3.65));
            foreach(bool front in new[]{true,false}) {
                double y=front?h.y_min:h.y_max,depth=front?-TEndCoverTapDepth:TEndCoverTapDepth;
                foreach(bool top in new[]{false,true}) {
                    var points=new List<double[]>();
                    foreach(var b in spec.bearings)foreach(var offset in TCoverHoles(b))
                        if((offset[1]>0)==top)points.Add(new[]{TShaft(spec,b.name).center_x+offset[0],top?offset[1]:h.axis_height+offset[1]});
                    // Upper housing is built around local Z=0 and lifted by axis_height.
                    (top?upper:lower).Add(TCircles((front?"Front":"Rear")+(top?"_Upper":"_Lower")+"_M6_EndCover_Taps",
                        new[]{0.0,y,0.0},new[]{1.0,0,0},new[]{0.0,0,1},depth,points,3.05));
                }
            }
            var c=TInspectionCenter(spec);
            upper.Add(new THatch().Opening("Inspection_Aperture",h.upper_height,-h.roof_thickness,c[0],c[1]));
            upper.Add(TCircles("Inspection_M5_Taps",new[]{0.0,0.0,h.upper_height},new[]{1.0,0,0},new[]{0.0,1,0},-8,
                TInspectionHoles(spec),2.55));
        }
        static double[][] TInspectionHoles(TwoStageSpec spec) {
            var c=TInspectionCenter(spec);
            return new THatch().Holes(c[0],c[1]);
        }
        static string TMakeSocketScrew(SldWorks app,string output,List<object> metrics,string name,
            double radius,double length,double headRadius,double headHeight,double hexFlats) {
            var doc=NewDocument(app,1,name);
            RevolvePolygon(doc,new[]{new[]{0.0,0.0},new[]{0.0,radius},
                new[]{length-.4,radius},new[]{length,radius-.4},new[]{length,0.0}},"Nominal_Shank");
            var headSketch=AuxBeginPlane(doc,3);var sm=doc.SketchManager;
            sm.CreateCircleByRadius(0,0,0,M(headRadius));
            double normalX=((double[])headSketch.ModelToSketchTransform.ArrayData)[2];
            AuxExtrude(doc,headHeight,normalX>0?-headHeight:0,"Socket_Head");
            double r=hexFlats/Math.Sqrt(3);var points=new List<double[]>();
            for(int i=0;i<6;i++){double angle=Math.PI*(i+.5)/3;points.Add(new[]{r*Math.Cos(angle),r*Math.Sin(angle)});}
            var curves=Enumerable.Range(0,6).Select(i=>new HouseCurve{kind="line",start=points[i],end=points[(i+1)%6]}).ToArray();
            HFeature(app,doc,new HouseFeatureSpec{name="Hex_Socket",kind="cut",origin=new[]{-headHeight,0.0,0.0},
                u=new[]{0.0,1,0},v=new[]{0.0,0,1},depth=Math.Min(3,headHeight-.8),curves=curves},new Dictionary<string,Feature>(),null);
            double major=2*radius;
            string note=major==12?"M12×1.75":major==6?"M6×1":"M5×0.8";
            double minor=major-(major==12?1.75:major==6?1:.8);
            AddCosmeticThread(doc,new[]{length-.4,0.0,0.0},new[]{1.0,0,0},radius,
                minor,length-.4,note,"External_"+note.Replace('×','x'));
            return SaveWithMetrics(app,doc,ModelPresentation.OutputPath(output,name+".SLDPRT"),metrics);
        }
        static string TMakeFlatWasher(SldWorks app,string output,List<object> metrics,string name,
            double inner,double outer,double thickness) {
            var doc=NewDocument(app,1,name);
            RevolvePolygon(doc,new[]{new[]{0.0,inner/2},new[]{0.0,outer/2},new[]{thickness,outer/2},new[]{thickness,inner/2}},"Flat_Washer");
            return SaveWithMetrics(app,doc,ModelPresentation.OutputPath(output,name+".SLDPRT"),metrics);
        }
        static string TMakePin(SldWorks app,string output,List<object> metrics) {
            var doc=NewDocument(app,1,"two_locating_pin");
            RevolvePolygon(doc,new[]{new[]{0.0,0.0},new[]{0.0,3.55},new[]{20.0,3.6},new[]{20.0,0.0}},"Locating_Pin");
            return SaveWithMetrics(app,doc,ModelPresentation.OutputPath(output,"two_locating_pin.SLDPRT"),metrics);
        }
        static string TMakeInspectionPart(SldWorks app,TwoStageSpec spec,string output,List<object> metrics,bool gasket) {
            var hatch=new THatch();double t=gasket?hatch.seal:hatch.plate;string name=gasket?"two_inspection_gasket":"two_inspection_plate";
            var features=new List<HouseFeatureSpec>{TRoundBox("Plate","boss",0,t,-hatch.x,-hatch.y,hatch.x,hatch.y,hatch.radius),
                gasket?hatch.Opening("Opening",t,-t,0,0):TCircles("Breather_Tap",new[]{0.0,0.0,t},new[]{1.0,0,0},new[]{0.0,1,0},-t,new[]{new[]{0.0,0}},5.1),
                TCircles("M5_Clearance",new[]{0.0,0.0,t},new[]{1.0,0,0},new[]{0.0,1,0},-t,
                    hatch.Holes(0,0),2.75)};
            return HPart(app,features.ToArray(),name,output,metrics,new[]{-hatch.x,-hatch.y,0.0,hatch.x,hatch.y,t});
        }
        static List<string> TMakeHardware(SldWorks app,TwoStageSpec spec,string output,List<object> metrics) {
            var paths=new List<string>{
                HMakeBolt(app,output,metrics,"two_hex_bolt_m8x80",4,80,13,5.3),
                HMakeBolt(app,output,metrics,"two_hex_bolt_m8x30",4,30,13,5.3),
                HMakeNut(app,output,metrics),
                TMakeFlatWasher(app,output,metrics,"two_flat_washer_8",9,16,1.3),
                TMakeSocketScrew(app,output,metrics,TEndCoverScrewName(spec),3,TEndCoverScrewLength(spec.end_cover_thickness),5,6,5),
                TMakeSocketScrew(app,output,metrics,"two_socket_screw_m5x10",2.5,10,4.2,5,4),
                TMakeSocketScrew(app,output,metrics,"two_socket_screw_m12x25",6,25,9,12,10),
                TMakeFlatWasher(app,output,metrics,"two_drain_seal_12",13,20.8,2.2),
                TMakePin(app,output,metrics),
                TMakeInspectionPart(app,spec,output,metrics,false),
                TMakeInspectionPart(app,spec,output,metrics,true)};
            foreach(var detail in TDetails(spec).GroupBy(d=>d.item.file).Select(g=>g.First()))
                paths.Add(TBuildDetail(app,detail,output,metrics));
            return paths;
        }
        static List<AssemblyInstance> TPlanHardware(TwoStageSpec spec) {
            var h=spec.housing;var list=new List<AssemblyInstance>();
            var down=new[]{0.0,0.0,-1.0};var up=new[]{0.0,0.0,1.0};var yAxis=new[]{0.0,1.0,0.0};
            foreach(var site in TFlangeSites(spec)) {
                string label=site.name;double thickness=site.longBolt?TEndFlangeHeight:10;
                double top=h.axis_height+thickness,bottom=h.axis_height-thickness;
                list.Add(HInstance(label+"_bolt",site.longBolt?"two_hex_bolt_m8x80":"two_hex_bolt_m8x30",
                    new[]{site.x,site.y,top+1.3},down,yAxis));
                list.Add(HInstance(label+"_upper_washer","two_flat_washer_8",new[]{site.x,site.y,top+1.3},down,yAxis));
                list.Add(HInstance(label+"_lower_washer","two_flat_washer_8",new[]{site.x,site.y,bottom},down,yAxis));
                list.Add(HInstance(label+"_nut","gb_hex_nut_m8",new[]{site.x,site.y,bottom-1.3},down,yAxis));
            }
            foreach(var bearing in spec.bearings)foreach(bool front in new[]{true,false}) {
                string side=front?"front":"rear";int index=0;
                foreach(var offset in TCoverHoles(bearing)) {
                    var origin=new[]{TShaft(spec,bearing.name).center_x+offset[0],
                        (front?h.y_min:h.y_max)+(front?-1:1)*(spec.end_cover_thickness+TJoint),
                        h.axis_height+offset[1]};
                    list.Add(HInstance(bearing.name+"_"+side+"_screw_"+(++index),TEndCoverScrewName(spec),
                        origin,front?yAxis:new[]{0.0,-1.0,0.0},up));
                }
            }
            var c=TInspectionCenter(spec);var hatch=new THatch();double gasketZ=h.axis_height+h.upper_height;
            list.Add(new AssemblyInstance{name="inspection_gasket",file="two_inspection_gasket.SLDPRT",x=c[0],y=c[1],z=gasketZ,
                placement=new[]{1.0,0,0,0,1,0,0,0,1,c[0],c[1],gasketZ}});
            list.Add(new AssemblyInstance{name="inspection_plate",file="two_inspection_plate.SLDPRT",x=c[0],y=c[1],z=gasketZ+hatch.seal,
                placement=new[]{1.0,0,0,0,1,0,0,0,1,c[0],c[1],gasketZ+hatch.seal}});
            int screw=0;foreach(var hole in TInspectionHoles(spec))
                list.Add(HInstance("inspection_screw_"+(++screw),"two_socket_screw_m5x10",
                    new[]{hole[0],hole[1],gasketZ+hatch.stack},down,yAxis));
            int pin=0;foreach(var point in TPinSites(spec))
                list.Add(HInstance("locating_pin_"+(++pin),"two_locating_pin",
                    new[]{point[0],point[1],h.axis_height+10},down,yAxis));
            var inward=new[]{1.0,0,0};double drainY=(h.y_min+h.y_max)/2,drainX=h.x_min-6.5-2.2;
            list.Add(HInstance("drain_screw","two_socket_screw_m12x25",new[]{drainX,drainY,TDrainHeight(spec)},inward,up));
            list.Add(HInstance("drain_seal","two_drain_seal_12",new[]{drainX,drainY,TDrainHeight(spec)},inward,up));
            list.AddRange(TDetails(spec).Select(d=>d.item));
            return list;
        }
        static void TMateAtHole(SldWorks app,ModelDoc2 doc,AssemblyDoc assembly,
            Component2 axisDriver,Component2 axialDriver,Component2 driven,
            double driverRadius,double drivenRadius,double[] axis,double[] point,int axialWorldAxis,
            string label,List<TwoStageMateRecord> records) {
            GenerationControl.Checkpoint(PluginLanguage.Text("正在配合：","Mating: ")+ModelPresentation.Name(driven.GetPathName()));
            TRecord(records,axisDriver,driven,"concentric",HConcentric(app,doc,assembly,axisDriver,driven,
                driverRadius,drivenRadius,axis,point,label+"_axis"));
            var a=(double[])axialDriver.Transform2.ArrayData;var b=(double[])driven.Transform2.ArrayData;
            double distance=Math.Abs(b[9+axialWorldAxis]-a[9+axialWorldAxis])*1000;
            TRecord(records,axialDriver,driven,distance<1e-6?"coincident":"distance",
                TPlaneMate(app,doc,assembly,axialDriver,OPlaneForWorldAxis(axialDriver,axialWorldAxis),
                    driven,OPlaneForWorldAxis(driven,axialWorldAxis),distance,label+"_seat"));
        }
        static void TMateHardware(SldWorks app,ModelDoc2 doc,AssemblyDoc assembly,TwoStageSpec spec,
            Dictionary<string,Component2> parts,List<TwoStageMateRecord> records) {
            var housing=parts["housing"];var cover=parts["cover"];double z=spec.housing.axis_height;
            // The drain pair is checked before the repeated fasteners so a
            // failed seat is reported before processing the whole batch.
            var port=new[]{spec.housing.x_min-6.5,(spec.housing.y_min+spec.housing.y_max)/2,TDrainHeight(spec)};
            var drain=parts["drain_screw"];
            TMateAtHole(app,doc,assembly,housing,housing,drain,6,6,new[]{1.0,0,0},port,0,"drain_screw",records);
            TMateAtHole(app,doc,assembly,drain,drain,parts["drain_seal"],6,6.5,
                new[]{1.0,0,0},port,0,"drain_seal",records);
            foreach(var site in TFlangeSites(spec)) {
                var bolt=parts[site.name+"_bolt"];var upper=parts[site.name+"_upper_washer"];
                var lower=parts[site.name+"_lower_washer"];var nut=parts[site.name+"_nut"];
                var point=new[]{site.x,site.y,z};var axis=new[]{0.0,0.0,1.0};
                TMateAtHole(app,doc,assembly,cover,housing,bolt,4.5,4,axis,point,2,site.name+"_bolt",records);
                TMateAtHole(app,doc,assembly,bolt,bolt,upper,4,4.5,axis,point,2,site.name+"_upper_washer",records);
                TMateAtHole(app,doc,assembly,bolt,bolt,lower,4,4.5,axis,point,2,site.name+"_lower_washer",records);
                TMateAtHole(app,doc,assembly,bolt,bolt,nut,4,4,axis,point,2,site.name+"_nut",records);
            }
            foreach(var bearing in spec.bearings)foreach(bool front in new[]{true,false}) {
                string side=front?"front":"rear";var cap=parts[bearing.name+"_"+side+"_end_cover"];
                int index=0;foreach(var offset in TCoverHoles(bearing)) {
                    var screw=parts[bearing.name+"_"+side+"_screw_"+(++index)];
                    var point=new[]{TShaft(spec,bearing.name).center_x+offset[0],
                        front?spec.housing.y_min:spec.housing.y_max,z+offset[1]};
                    TMateAtHole(app,doc,assembly,cap,cap,screw,3.4,3,new[]{0.0,1.0,0.0},point,1,
                        bearing.name+"_"+side+"_screw_"+index,records);
                }
            }
            var gasket=parts["inspection_gasket"];var plate=parts["inspection_plate"];
            ODatum3(app,doc,assembly,cover,gasket,"inspection_gasket",records);
            ODatum3(app,doc,assembly,cover,plate,"inspection_plate",records);
            int n=0;foreach(var hole in TInspectionHoles(spec)) {
                var screw=parts["inspection_screw_"+(++n)];
                TMateAtHole(app,doc,assembly,plate,plate,screw,2.75,2.5,new[]{0.0,0.0,1.0},
                    new[]{hole[0],hole[1],z+spec.housing.upper_height},2,"inspection_screw_"+n,records);
            }
            // Solve the plate before using it as the vent datum. Otherwise the floating plate can move into the roof.
            foreach(var d in TDetails(spec)) {
                var item=d.item;
                if(item.name=="two_dipstick") {
                    var gauge=parts[item.name];
                    TRecord(records,housing,gauge,"concentric",HConcentric(app,doc,assembly,housing,gauge,
                        6.1,6,TDipAxis(),TDipSeat(spec),"two_dipstick_axis"));
                    TRecord(records,housing,gauge,"distance",TAddMate(app,doc,assembly,gauge,()=>{
                        var face=housing.FeatureByName("油标安装基准")??housing.FeatureByName("Dipstick datum");
                        return face!=null&&TSelectMatePlane(doc,face,false)&&TSelectMatePlane(doc,TPlane(gauge,2),true);
                    },5,TDipHead,"two_dipstick_seat"));
                } else if(item.name=="two_vent") {
                    var driver=plate;
                    TMateAtHole(app,doc,assembly,driver,driver,parts[item.name],5.1,5,new[]{0.0,0,1},
                        new[]{item.x,item.y,item.z},2,item.name,records);
                } else if(d.drilled!=null)ODatum3(app,doc,assembly,parts["housing"],parts[item.name],item.name,records);
                else {
                    var b=TBearing(spec,item.name.Split('_')[0]);
                    var driver=parts[b.name+"_bearing_"+(item.name.Contains("_front_")?"front":"rear")];
                    bool collar=item.name.EndsWith("_collar");
                    TMateAtHole(app,doc,assembly,driver,parts["housing"],parts[item.name],
                        collar?b.inner_diameter/2:b.outer_diameter/2,collar?b.inner_diameter/2:b.outer_diameter/2-1.5,
                        new[]{0.0,1,0},new[]{item.x,item.y,item.z},1,item.name,records);
                }
            }
            for(int i=1;i<=2;i++)ODatum3(app,doc,assembly,housing,parts["locating_pin_"+i],"locating_pin_"+i,records);
        }
    }
}
