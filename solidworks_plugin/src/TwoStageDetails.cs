using System;
using System.Collections.Generic;
using System.Linq;
using SolidWorks.Interop.sldworks;

namespace ReducerSW {
    public static partial class Generator {
        // Dimensions in mm. Each end is measured from the housing face towards
        // the bearing. The end cover's mounting flange sits outside the gasket.
        const double TJoint=1;
        static bool TDetailed(TwoStageSpec s) {return s.hardware_version==2;}
        static double TDrainHeight(TwoStageSpec s){return TDetailed(s)?Math.Max(20,s.housing.floor_thickness+7):20;}
        static double TShim(TwoStageBearingSet b){return b.name=="intermediate"?.5:1;}
        static double TEndGap(TwoStageHousing h,TwoStageBearingSet b,bool front) {
            return front?b.front_y-h.y_min:h.y_max-b.rear_y-b.width;
        }
        static double TCollarSpan(TwoStageSpec s,TwoStageBearingSet b,bool front) {
            var shaft=TShaft(s,b.name);
            double seat=front?b.front_y+b.width:b.rear_y;
            // Clip to the inner shoulder and to the gear face (a wheel may overhang its seat).
            for(int i=0;i<shaft.sections.Length;i++) {
                double a=TY(shaft,TStart(shaft,i)),z=TY(shaft,TStart(shaft,i+1));
                if(Math.Abs(shaft.sections[i].diameter-b.inner_diameter)>1e-5 ||
                    (front?Math.Min(a,z)>b.front_y+1e-5:Math.Max(a,z)<b.rear_y+b.width-1e-5))continue;
                if(seat<Math.Min(a,z)-1e-5||seat>Math.Max(a,z)+1e-5)continue;
                double end=front?Math.Max(a,z):Math.Min(a,z);
                if(b.name=="intermediate")end=front?Math.Min(end,s.low_pair.pinion_start_y):
                    Math.Max(end,s.high_pair.wheel_start_y+s.high_pair.wheel_width);
                if(b.name=="output"&&front)end=Math.Min(end,s.low_pair.wheel_start_y);
                return front?end-seat:seat-end;
            }
            return 0;
        }
        sealed class TDetail {
            public AssemblyInstance item;
            public double[][] section;
            public TwoStageBearingSet drilled;
        }
        static double[][] TSection(params double[] coords) {
            return Enumerable.Range(0,coords.Length/2).Select(i=>new[]{coords[2*i],coords[2*i+1]}).ToArray();
        }
        const double TDipHead=18;
        static readonly double TDiagonal=Math.Sqrt(.5);
        static double[] TDipAxis(){return new[]{TDiagonal,0,-TDiagonal};}
        static double[] TDipSeat(TwoStageSpec s) {
            var h=s.housing;
            double y=Math.Max((h.y_min+h.y_max)/2+26,s.low_pair.wheel_start_y+s.low_pair.wheel_width+15);
            return new[]{h.x_min-13,y,h.axis_height-32};
        }
        static List<TDetail> TDetails(TwoStageSpec s) {
            var list=new List<TDetail>();var h=s.housing;
            foreach(var b in s.bearings)foreach(bool front in new[]{true,false}) {
                double x=TShaft(s,b.name).center_x,r=b.outer_diameter/2,d=b.inner_diameter/2;
                string tag=b.name+(front?"_front":"_rear");
                Action<string,string,double,double[][],TwoStageBearingSet> add=(suffix,file,y,profile,drill)=>{
                    list.Add(new TDetail{item=new AssemblyInstance{name=tag+suffix,file=file+".SLDPRT",x=x,y=y,z=h.axis_height,axis_y_direction=1},
                        section=profile,drilled=drill});
                };
                double shim=TShim(b);
                if(TEndGap(h,b,front)<shim)throw new ArgumentException(tag+" 端壁外侧没有轴承调整垫片空间。");
                add("_gasket",b.name+"_end_gasket",front?h.y_min-TJoint:h.y_max,
                    TSection(0,r+.1,0,TCapRadius(b),TJoint,TCapRadius(b),TJoint,r+.1),b);
                add("_shim",b.name+"_bearing_shim",front?b.front_y-shim:b.rear_y+b.width,
                    TSection(0,r-3.6,0,r-1.5,shim,r-1.5,shim,r-3.6),null);
                double span=TCollarSpan(s,b,front);
                // Direct shoulder contact needs no separate spacer.
                if(span<.5)continue;
                double hub=d+Math.Min(4,(r-d)*.32),a=span*.33,z=span*.66;
                add("_collar",tag+"_collar",front?b.front_y+b.width:b.rear_y-span,
                    TSection(0,d,0,hub,a,hub,a,r-.3,z,r-.3,z,hub,span,hub,span,d),null);
            }
            var c=TInspectionCenter(s);double roof=h.axis_height+h.upper_height;
            var up=new[]{0.0,0,1};var side=new[]{0.0,1,0};
            list.Add(new TDetail{item=HInstance("two_vent","two_vent",new[]{c[0],c[1],roof+new THatch().stack-10},up,side),
                section=TSection(0,2,0,5,10,5,10,8,13,8,13,6,26,6,26,12.5,30,12.5,33,7,33,0,22,0,22,2)});
            var seat=TDipSeat(s);var axis=TDipAxis();
            var head=seat.Select((v,i)=>v-TDipHead*axis[i]).ToArray();
            double length=(head[2]-h.floor_thickness-5)/TDiagonal;
            list.Add(new TDetail{item=HInstance("two_dipstick","two_dipstick",head,axis,side),
                section=TSection(0,0,0,8,2,10,6,10,6,8,TDipHead,8,TDipHead,6,28,6,28,3,
                    length-33,3,length-33,3.25,length-32,3.25,length-32,3,
                    length-11,3,length-11,3.25,length-10,3.25,length-10,3,length,3,length,0)});
            return list;
        }
        static string TBuildDetail(SldWorks app,TDetail detail,string output,List<object> metrics) {
            string name=System.IO.Path.GetFileNameWithoutExtension(detail.item.file);
            var doc=NewDocument(app,1,name);
            RevolvePolygon(doc,detail.section,"Section_Revolve");
            if(detail.drilled!=null)
                HFeature(app,doc,TCircles("M6_Clearance",new[]{0.0,0,0},new[]{0.0,1,0},new[]{0.0,0,1},TJoint,
                    TCoverHoles(detail.drilled),3.4),new Dictionary<string,Feature>(),null);
            if(name=="two_vent")
                HFeature(app,doc,TCircles("Breather_Channel",new[]{0.0,0.0,7},new[]{1.0,0,0},new[]{0.0,1,0},-14,
                    new[]{new[]{19.0,0}},2),new Dictionary<string,Feature>(),null);
            return SaveWithMetrics(app,doc,ModelPresentation.OutputPath(output,detail.item.file),metrics);
        }
        static double[][] TCoverSection(TwoStageSpec s,TwoStageShaft shaft,TwoStageBearingSet b,string name,bool front) {
            double t=s.end_cover_thickness,r=b.outer_diameter/2;
            double length=t+TJoint+TEndGap(s.housing,b,front)-TShim(b);
            double face=front?s.housing.y_min-TJoint-t:s.housing.y_max+TJoint+t;
            double station=(face-shaft.origin_y)/shaft.axis_direction;
            double sign=(front?1:-1)*shaft.axis_direction;
            double bore=TEndCoverShaftDiameter(shaft,station,station+sign*t)/2;
            double cavity=Math.Max(r-4,TEndCoverShaftDiameter(shaft,station,station+sign*length)/2+.5);
            if(cavity>=r-.2||bore+.8>=cavity)throw new ArgumentException(name+" 端盖止口壁厚不足。");
            var outline=new List<double[]>(TSection(0,TCapRadius(b)-1,.8,TCapRadius(b),t,TCapRadius(b),t,r-.1,length,r-.1,length,cavity,t-2,cavity));
            if(bore>0) {
                double inner=bore+.5,groove=Math.Min(cavity-.3,bore+2.6);
                outline.AddRange(TSection(t-2,inner,3,inner,3,groove,1,groove,1,inner,0,inner));
            } else outline.AddRange(TSection(t-2,0,0,0));
            if(!front)foreach(var p in outline)p[0]=length-p[0];
            return outline.ToArray();
        }
        static void TCheckDetails(TwoStageSpec s) {
            var h=s.housing;double mid=(h.y_min+h.y_max)/2;
            if(h.y_max-h.y_min<96 || mid-5<=h.y_min+h.front_wall || mid+5>=h.y_max-h.rear_wall)
                throw new ArgumentException(PluginLanguage.Text("箱体轴向空间不足，请检查底脚、油标和端壁。","Insufficient room for feet and dipstick between end walls."));
            var seat=TDipSeat(s);var hatch=new THatch();var c=TInspectionCenter(s);
            if(seat[1]+12>=h.y_max-h.rear_wall ||
                seat[2]-h.floor_thickness-5<=Math.Max(44,h.side_wall+23) ||
                seat[0]+seat[2]-h.floor_thickness>=TShaft(s,"output").center_x-TShaft(s,"output").sections.Max(v=>v.diameter)/2-4)
                throw new ArgumentException(PluginLanguage.Text("斜油标空间不足，请检查箱座高度、后壁及低速齿轮位置。","Not enough room for the angled gauge. Check housing height, rear wall and wheel location."));
            if(c[0]-hatch.x<=h.x_min||c[0]+hatch.x>=h.x_max||mid-hatch.openingY<=h.y_min+h.front_wall||
                mid+hatch.openingY>=h.y_max-h.rear_wall)
                throw new ArgumentException(PluginLanguage.Text("观察孔超出箱盖可用区域。","Inspection opening exceeds the available roof area."));
            foreach(var b in s.bearings) {
                double reach=TSeatRadius(b);
                if(reach>=Math.Min(h.axis_height,h.upper_height)-1)
                    throw new ArgumentException(PluginLanguage.Text("轴承座加强凸台超出箱体高度。","Bearing boss exceeds housing height."));
                foreach(var site in TFlangeSites(s).Where(v=>v.longBolt)) {
                    double gap=Math.Max(0,Math.Abs(TShaft(s,b.name).center_x-site.x)-8);
                    if(gap*gap+TEndFlangeHeight*TEndFlangeHeight<=(reach+.5)*(reach+.5))
                        throw new ArgumentException(PluginLanguage.Text("轴承座与合箱螺栓垫圈间距不足，请调整箱体宽度或轴间距。","Insufficient clearance between a bearing boss and flange washer."));
                }
            }
            if(Math.Min(h.front_wall,h.rear_wall)<33||h.x_max-TShaft(s,"input").center_x<TSeatRadius(TBearing(s,"input"))+10||
                TShaft(s,"output").center_x-h.x_min<TSeatRadius(TBearing(s,"output"))+18)
                throw new ArgumentException(PluginLanguage.Text("端壁或两侧空间不足，请检查竖筋、底脚和轴承座尺寸。","Insufficient room for the bearing pads, upright ribs or mounting feet."));
            if(TDrainHeight(s)+11>=h.axis_height-TEndFlangeHeight)
                throw new ArgumentException(PluginLanguage.Text("放油螺塞与法兰间距不足。","Insufficient clearance between drain plug and flange."));
            foreach(var detail in TDetails(s))ValidateSection(detail.section);
            foreach(var b in s.bearings)foreach(bool front in new[]{true,false})
                ValidateSection(TCoverSection(s,TShaft(s,b.name),b,b.name,front));
        }
        static string TDetailedEndCover(SldWorks app,TwoStageSpec s,TwoStageShaft shaft,TwoStageBearingSet b,
            string name,bool front,string output,List<object> metrics) {
            double t=s.end_cover_thickness;
            var outline=TCoverSection(s,shaft,b,name,front);
            var doc=NewDocument(app,1,name);
            RevolvePolygon(doc,outline,"End_Cover_Revolve");
            HFeature(app,doc,TCircles("M6_Clearance",new[]{front?0.0:TJoint+TEndGap(s.housing,b,false)-TShim(b),0,0},new[]{0.0,1,0},new[]{0.0,0,1},t,
                TCoverHoles(b),3.4),new Dictionary<string,Feature>(),null);
            return SaveWithMetrics(app,doc,ModelPresentation.OutputPath(output,name+".SLDPRT"),metrics);
        }
        static double TCapY(TwoStageSpec s,TwoStageBearingSet b,bool front) {
            if(!TDetailed(s))return front?s.housing.y_min-s.end_cover_thickness:s.housing.y_max;
            return front?s.housing.y_min-TJoint-s.end_cover_thickness:b.rear_y+b.width+TShim(b);
        }
        static HouseFeatureSpec TRoundBox(string name,string kind,double z,double depth,double l,double f,double r,double b,double a) {
            var feature=TBoxFeature(name,kind,z,depth,l,f,r,b);
            if(a<=0)return feature;
            double k=a/Math.Sqrt(2);
            var p=TSection(l+a,f,r-a,f,r,f+a,r,b-a,r-a,b,l+a,b,l,b-a,l,f+a);
            var mid=TSection(r-a+k,f+a-k,r-a+k,b-a+k,l+a-k,b-a+k,l+a-k,f+a-k);
            feature.curves=Enumerable.Range(0,8).Select(i=>new HouseCurve{kind=i%2==0?"line":"arc",
                start=p[i],end=p[(i+1)%8],mid=i%2==0?null:mid[i/2]}).ToArray();
            return feature;
        }

        // Sketches 97/98 in the seat and 94-102 in the lid use the same six shaft stations.
        static double TSeatRadius(TwoStageBearingSet b) {
            return b.outer_diameter/2+(b.name=="output"?17.5:b.name=="intermediate"?16.5:14);
        }
        static double TCapRadius(TwoStageBearingSet b) {
            return b.outer_diameter/2+(b.name=="output"?18.6:b.name=="intermediate"?12:14.5);
        }
        static void TSeatRibs(List<HouseFeatureSpec> features,string name,double x,double y,bool front,
            double split,bool upper,double radius,double inset,double height) {
            double sign=upper?1:-1,inward=front?1:-1;
            var a=new[]{x-radius,split};var b=new[]{x+radius,split};
            features.Add(new HouseFeatureSpec{name=name+"_Boss",kind="boss",origin=new[]{0.0,y,0},
                u=new[]{1.0,0,0},v=new[]{0.0,0,1},depth=-inward*(inset+.5),
                curves=new[]{new HouseCurve{kind="line",start=a,end=b},
                    new HouseCurve{kind="arc",start=b,mid=new[]{x,split+sign*radius},end=a}}});
            if(upper)height=Math.Min(height,radius+inset);
            if(height<=radius+1)return;
            double root=split+sign*(radius-1),tip=split+sign*height,wall=y+inward*(inset+.5);
            // The lower web is flush with the bearing face down to the sole plate.
            // Only the upper web has a diagonal edge.
            var p=upper?TSection(y,root,y,split+radius,wall,tip,wall,root)
                       :TSection(y,root,y,tip,wall,tip,wall,root);
            features.Add(new HouseFeatureSpec{name=name+(upper?"_Sloped_Rib":"_Vertical_Rib"),kind="boss",
                origin=new[]{x-3,0.0,0},u=new[]{0.0,1,0},v=new[]{0.0,0,1},depth=6,
                curves=Enumerable.Range(0,p.Length).Select(i=>new HouseCurve{kind="line",start=p[i],end=p[(i+1)%p.Length]}).ToArray()});
        }
        // Lid ribs 16/17, fillet 10 and cut 39. Intersect the horizontal top
        // with the curved roof and machine both eyes before hollowing the casting.
        static void TLiftingEyes(TwoStageHousing h,double radius,List<HouseFeatureSpec> upper) {
            double mid=(h.y_min+h.y_max)/2,tip=Math.Min(87.8,h.upper_height-6);
            double rise=Math.Max(0,tip-(h.upper_height-radius));
            double embed=radius-Math.Sqrt(Math.Max(0,radius*radius-rise*rise))+2;
            foreach(bool left in new[]{true,false}) {
                string side=left?"Left":"Right";
                double dir=left?-1:1,edge=left?h.x_min:h.x_max;
                double outer=edge+dir*22.1,inner=edge-dir*embed,cx=outer-dir*13,cz=tip-13;
                var a=new[]{inner,9.9};var b=new[]{outer,9.9};var c=new[]{outer,cz};
                var d=new[]{cx,tip};var e=new[]{inner,tip};
                upper.Add(new HouseFeatureSpec{name=side+"_Lifting_Eye",kind="boss",origin=new[]{0.0,mid+5.2,0},
                    u=new[]{1.0,0,0},v=new[]{0.0,0,1},depth=10.4,
                    curves=new[]{new HouseCurve{kind="line",start=a,end=b},new HouseCurve{kind="line",start=b,end=c},
                    new HouseCurve{kind="arc",start=c,mid=new[]{cx+dir*13*TDiagonal,cz+13*TDiagonal},end=d},
                    new HouseCurve{kind="line",start=d,end=e},new HouseCurve{kind="line",start=e,end=a}}});
                upper.Add(TBoreFeature(side+"_Lifting_Eye_Hole",mid+5.2,10.4,cx,cz,5.2));
            }
        }
        static HouseFeatureSpec TRoundedRoof(string name,string kind,double y,double span,double left,double right,double top,double r) {
            double k=r/Math.Sqrt(2);
            var a=new[]{left,0.0};var b=new[]{right,0.0};var c=new[]{right,top-r};
            var d=new[]{right-r,top};var e=new[]{left+r,top};var f=new[]{left,top-r};
            return new HouseFeatureSpec{name=name,kind=kind,origin=new[]{0.0,y,0},u=new[]{1.0,0,0},v=new[]{0.0,0,1},depth=-span,
                curves=new[]{new HouseCurve{kind="line",start=a,end=b},new HouseCurve{kind="line",start=b,end=c},
                new HouseCurve{kind="arc",start=c,mid=new[]{right-r+k,top-r+k},end=d},new HouseCurve{kind="line",start=d,end=e},
                new HouseCurve{kind="arc",start=e,mid=new[]{left+r-k,top-r+k},end=f},new HouseCurve{kind="line",start=f,end=a}}};
        }

        static void TCastHousing(TwoStageSpec s,List<HouseFeatureSpec> lower,List<HouseFeatureSpec> upper) {
            var h=s.housing;double l=h.x_min,r=h.x_max,y=h.y_min,end=h.y_max,mid=(y+end)/2;
            double z=h.axis_height,top=h.upper_height;
            double front=Math.Min(30.46,h.front_wall-6),back=Math.Min(30.46,h.rear_wall-6);
            double margin=new THatch().x+2;
            double roofRadius=Math.Min(top-2,Math.Min(r-TShaft(s,"input").center_x+38,
                Math.Min(TInspectionCenter(s)[0]-l-margin,r-TInspectionCenter(s)[0]-margin)));
            double innerRadius=Math.Max(2,roofRadius-Math.Max(h.side_wall,h.roof_thickness));
            lower.Clear();upper.Clear();
            lower.Add(TRoundBox("Base_Plate","boss",0,13,l,y,r,end,15.6));
            lower.Add(TRoundBox("Lower_Outer","boss",12.9,z-12.9,l,y+front,r,end-back,8.45));
            upper.Add(TRoundedRoof("Upper_Outer","boss",y+front,end-y-front-back,l,r,top,roofRadius));
            // A thin continuous rim plus local pads leaves the bearing faces exposed.
            lower.Add(TRoundBox("Lower_Flange","boss",z-10,10,l-22.1,y+5,r+22.1,end-5,13));
            upper.Add(TRoundBox("Upper_Flange","boss",0,10,l-22.1,y+5,r+22.1,end-5,13));
            TLiftingEyes(h,roofRadius,upper);
            var sites=TFlangeSites(s).Where(p=>p.longBolt).ToArray();
            foreach(bool near in new[]{true,false}) {
                double face=near?y:end,inset=near?front:back;
                string label=near?"Front":"Rear";
                double lo=near?y+5:end-inset-.5,hi=near?y+inset+.5:end-5;
                double min=sites.Min(p=>p.x)-12,max=sites.Max(p=>p.x)+12;
                lower.Add(TRoundBox(label+"_Lower_Pad","boss",z-TEndFlangeHeight,TEndFlangeHeight,min,lo,max,hi,6));
                upper.Add(TRoundBox(label+"_Upper_Pad","boss",0,TEndFlangeHeight,min,lo,max,hi,6));
                foreach(var b in s.bearings) {
                    double cx=TShaft(s,b.name).center_x,reach=TSeatRadius(b);
                    TSeatRibs(lower,b.name+"_"+label+"_Lower",cx,face,near,z,false,reach,inset,z-12.9);
                    TSeatRibs(upper,b.name+"_"+label+"_Upper",cx,face,near,0,true,reach,inset,top-7);
                }
            }
            lower.Add(TBoxFeature("Lower_Cavity","cut",z,-(z-h.floor_thickness),l+h.side_wall,y+h.front_wall,r-h.side_wall,end-h.rear_wall));
            upper.Add(TRoundedRoof("Upper_Cavity","cut",y+h.front_wall,end-y-h.front_wall-h.rear_wall,
                l+h.side_wall,r-h.side_wall,top-h.roof_thickness,innerRadius));
            var holes=new List<double[]>();
            foreach(double x in new[]{l+19,r-19})foreach(double station in new[]{y+14,end-14})holes.Add(new[]{x,station});
            lower.Add(TCircles("Base_Bolt_Clearance",new[]{0.0,0.0,13},new[]{1.0,0,0},new[]{0.0,1,0},-13,holes,6.5));
            lower.Add(TCircles("Base_Bolt_Counterbore",new[]{0.0,0.0,13},new[]{1.0,0,0},new[]{0.0,1,0},-1.95,holes,12));
            var seat=TDipSeat(s);var v=new[]{TDiagonal,0,TDiagonal};var u=new[]{0.0,1,0};
            var zero=new[]{new[]{0.0,0}};
            var pad=TCircles("Dipstick_Boss",seat,u,v,(13+h.side_wall)/TDiagonal,zero,12);
            pad.kind="boss";lower.Add(pad);
            lower.Add(TCircles("Dipstick_Bore",seat,u,v,(13+h.side_wall)/TDiagonal+8,zero,6.1));
            var port=new[]{l-6.5,mid,TDrainHeight(s)};
            var boss=TCircles("Drain_Boss",port,u,new[]{0.0,0,1},6.6,zero,11.7);
            boss.kind="boss";lower.Add(boss);
            lower.Add(TCircles("Drain_M12_Tap",port,u,new[]{0.0,0,1},6.5+h.side_wall,zero,6));
        }
    }
}

