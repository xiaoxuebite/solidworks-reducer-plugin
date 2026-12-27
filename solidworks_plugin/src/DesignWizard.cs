using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;

namespace ReducerSW {
    // Engineering calculations run outside the COM thread. All SOLIDWORKS
    // calls remain in the form's STA completion callback.
    public sealed class DesignWizard : Form {
        sealed class Field {
            public string Key, Label, Unit; public DataGridViewCell Cell;
            public bool Numeric, AutoInput, ModelApplied=true;
        }
        sealed class Choice { public string Value {get;set;} public string Text {get;set;} }
        readonly SldWorks app;
        readonly Func<Dictionary<string,object>,Dictionary<string,object>> bridge;
        readonly JavaScriptSerializer json=new JavaScriptSerializer{MaxJsonLength=Int32.MaxValue};
        readonly Dictionary<string,Field> fields=new Dictionary<string,Field>();
        readonly List<DataGridView> editableGrids=new List<DataGridView>();
        readonly ListBox navigation=new ListBox{Dock=DockStyle.Fill,BorderStyle=BorderStyle.None,ItemHeight=47,IntegralHeight=false};
        readonly Panel content=new Panel{Dock=DockStyle.Fill};
        readonly Panel[] pages=new Panel[8];
        readonly Label heading=new Label{Dock=DockStyle.Top,Height=51,Padding=new Padding(15,12,0,0),Font=new Font("Microsoft YaHei UI",15,FontStyle.Bold)};
        readonly Label status=new Label{Dock=DockStyle.Bottom,Height=46,Padding=new Padding(12,9,12,4),BackColor=Color.FromArgb(235,241,247)};
        readonly FlowLayoutPanel toolbar=ActionBar(DockStyle.Top);
        readonly FlowLayoutPanel footer=ActionBar(DockStyle.Bottom);
        readonly TextBox projectName=new TextBox{Text=PluginLanguage.Text("一级圆柱齿轮减速器设计","One-stage cylindrical gear reducer")}, designer=new TextBox(), projectNumber=new TextBox(), projectDate=new TextBox{Text=DateTime.Now.ToString("yyyy-MM-dd")}, notes=new TextBox{Multiline=true,Height=110,ScrollBars=ScrollBars.Vertical};
        readonly DataGridView results=Grid(true), checks=Grid(true), layoutResults=Grid(true);
        readonly TextBox calculationProcess=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,BackColor=Color.White,Font=new Font("Microsoft YaHei UI",10),Margin=new Padding(8)};
        readonly TextBox generationSummary=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,BackColor=Color.White};
        readonly TextBox conclusion=new TextBox{Dock=DockStyle.Bottom,Height=135,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,BackColor=Color.White};
        readonly TextBox outputLocation=new TextBox{Dock=DockStyle.Top,ReadOnly=true};
        readonly CheckBox advanced=new CheckBox{Text=PluginLanguage.Text("生成前打开详细尺寸编辑器（更改后需重新复核工程校核）","Open detailed dimensions before generation (recheck after editing)"),AutoSize=true};
        readonly CheckBox linkedGeometry=new CheckBox{Text=PluginLanguage.Text("按轴承、齿宽与轴向尺寸链联动轴段（显示调整项）","Link shaft segments to bearings, gear widths, and the axial dimension chain"),Checked=true,Dock=DockStyle.Top,Height=30};
        readonly Button autoButton=ActionBarButton(PluginLanguage.Text("自动设计方案","Automatic design"),148), calculateButton=ActionBarButton(PluginLanguage.Text("重新计算与校核","Recalculate and check"),148);
        readonly Button generateButton=new Button{Text=PluginLanguage.Text("生成 SOLIDWORKS 模型","Generate SOLIDWORKS model"),Width=205,Height=32}, exportButton=new Button{Text=PluginLanguage.Text("保存建模方案","Save modeling plan"),Width=130,Height=32}, reportButton=new Button{Text=PluginLanguage.Text("生成设计说明书","Create design report"),Width=145,Height=32};
        readonly Button openOutput=new Button{Text=PluginLanguage.Text("打开模型目录","Open model folder"),Width=130,Height=32}, openReport=new Button{Text=PluginLanguage.Text("打开说明书","Open report"),Width=120,Height=32};
        Dictionary<string,object> design, schema=new Dictionary<string,object>();
        bool applying, dirty=true, busy, schemaReady;
        string modelParametersFile, outputFolder, reportFile, workFolder;
        static readonly string[] Titles={PluginLanguage.Text("项目信息","Project"),PluginLanguage.Text("工况输入","Operating conditions"),PluginLanguage.Text("传动设计","Gear design"),PluginLanguage.Text("传动结果","Transmission results"),PluginLanguage.Text("轴系与支承","Shafts and supports"),PluginLanguage.Text("箱体与附件","Housing and accessories"),PluginLanguage.Text("强度与寿命","Strength and service life"),PluginLanguage.Text("生成模型","Generate models")};

        readonly Dictionary<string,object> initialProject;
        public DesignWizard(SldWorks application):this(application,DesignBridge.Call) {}
        public DesignWizard(SldWorks application,Dictionary<string,object> project):this(application) {initialProject=project;}
        internal DesignWizard(SldWorks application,Func<Dictionary<string,object>,Dictionary<string,object>> call) {
            SuspendLayout();
            ToolbarIcons.ApplyWindowIcon(this);
            app=application;bridge=call;
            Text=PluginLanguage.Text("一级减速器 — 完整设计流程","One-stage reducer — Design");Width=1180;Height=825;MinimumSize=new Size(970,650);
            StartPosition=FormStartPosition.CenterScreen;Font=new Font("Microsoft YaHei UI",10);BackColor=Color.White;
            var left=new Panel{Dock=DockStyle.Left,Width=190,Padding=new Padding(8,15,8,8),BackColor=Color.FromArgb(240,244,249)};
            for(int i=0;i<Titles.Length;i++)navigation.Items.Add((i+1)+".  "+Titles[i]);
            navigation.SelectedIndexChanged+=(s,e)=>SelectPage(navigation.SelectedIndex);left.Controls.Add(navigation);
            Controls.Add(content);Controls.Add(left);Controls.Add(footer);Controls.Add(status);Controls.Add(toolbar);Controls.Add(heading);
            AddButton(toolbar,PluginLanguage.Text("打开项目","Open project"),OpenProject);AddButton(toolbar,PluginLanguage.Text("保存项目","Save project"),SaveProject);
            toolbar.Controls.Add(autoButton);toolbar.Controls.Add(calculateButton);
            AddButton(toolbar,PluginLanguage.Text("设计参考图表","Reference charts"),()=>ShowReferences(this,Error));
            autoButton.Click+=(s,e)=>Compute(true);calculateButton.Click+=(s,e)=>Compute(false);
            AddButton(footer,PluginLanguage.Text("下一步 →","Next →"),()=>navigation.SelectedIndex=Math.Min(7,navigation.SelectedIndex+1));
            AddButton(footer,PluginLanguage.Text("← 上一步","← Back"),()=>navigation.SelectedIndex=Math.Max(0,navigation.SelectedIndex-1));
            for(int i=0;i<pages.Length;i++){pages[i]=new Panel{Dock=DockStyle.Fill,Padding=new Padding(14,6,14,12),Visible=false};content.Controls.Add(pages[i]);}
            BuildProject();BuildOperating();BuildGears();BuildResults();BuildShafts();BuildHousing();BuildChecks();BuildGeneration();
            navigation.SelectedIndex=0;UpdateActions();status.Text=PluginLanguage.Text("填写工况后点击“自动设计方案”，也可编辑已有方案并重新校核。","Enter operating conditions and choose Automatic design, or edit and recheck an existing design.");
            Shown+=(s,e)=>{
                // Apply after font/DPI scaling so the footer stays above the
                // taskbar on the current display's usable work area.
                var area=Screen.FromControl(this).WorkingArea;
                MinimumSize=new Size(Math.Min(MinimumSize.Width,area.Width),Math.Min(MinimumSize.Height,area.Height));
                Width=Math.Min(Width,area.Width);Height=Math.Min(Height,area.Height);
                Location=new Point(area.Left+(area.Width-Width)/2,area.Top+(area.Height-Height)/2);
                LoadSchema();
            };
            FormClosing+=(s,e)=>{
                if(!busy)return;
                e.Cancel=true;
                if(GenerationControl.RequestStop()) {
                    closeAfterGeneration=true;
                    status.Text=PluginLanguage.Text("正在停止建模，完成清理后关闭窗口。","Stopping generation. The window will close after cleanup.");
                } else status.Text=PluginLanguage.Text("正在处理设计数据，请完成后再关闭。","Wait for design processing to finish before closing.");
            };
            AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
            ResumeLayout(false);
        }

        internal static DataGridView Grid(bool readOnly) {
            var grid=new DataGridView{Dock=DockStyle.Fill,ReadOnly=readOnly,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
                AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,RowHeadersVisible=false,BackgroundColor=Color.White,
                BorderStyle=BorderStyle.FixedSingle,SelectionMode=DataGridViewSelectionMode.CellSelect,AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.AllCells};
            grid.DefaultCellStyle.WrapMode=DataGridViewTriState.True;
            grid.DefaultCellStyle.Padding=new Padding(3,4,3,4);
            grid.RowTemplate.MinimumHeight=30;
            grid.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            grid.ColumnHeadersDefaultCellStyle.Padding=new Padding(3,5,3,5);
            grid.CellPainting+=PaintCoefficientLabel;
            return grid;
        }
        static void PaintCoefficientLabel(object sender,DataGridViewCellPaintingEventArgs e) {
            if(e.RowIndex<0||e.ColumnIndex!=0) return;
            var label=e.FormattedValue as string;
            if(String.IsNullOrEmpty(label)) return;
            int symbolStart=label.LastIndexOf(' ')+1;
            switch(label.Substring(symbolStart)) {
                case "A0": case "KA": case "Kv": case "KH": case "KF":
                case "KHα": case "KFα": case "KHβ": case "KFβ":
                    break;
                default:
                    return;
            }

            string mainText=label.Substring(0,symbolStart+1);
            string subscript=label.Substring(symbolStart+1);
            var style=e.CellStyle;
            var font=style.Font;
            const TextFormatFlags flags=TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|
                TextFormatFlags.SingleLine|TextFormatFlags.PreserveGraphicsClipping;
            using(var subscriptFont=new Font(font.FontFamily,font.Size*0.75f,font.Style,font.Unit)) {
                Size mainSize=TextRenderer.MeasureText(e.Graphics,mainText,font,Size.Empty,flags);
                Size subscriptSize=TextRenderer.MeasureText(e.Graphics,subscript,subscriptFont,Size.Empty,flags);
                Rectangle bounds=e.CellBounds;
                bounds.X+=style.Padding.Left+2;
                bounds.Width-=style.Padding.Horizontal+4;
                bounds.Height-=1;
                int drop=Math.Max(1,mainSize.Height/8);
                int textHeight=mainSize.Height+drop;
                if(mainSize.Width+subscriptSize.Width>bounds.Width||textHeight>bounds.Height) return;

                e.Paint(e.ClipBounds,e.PaintParts&~DataGridViewPaintParts.ContentForeground);
                var color=(e.State&DataGridViewElementStates.Selected)!=0?style.SelectionForeColor:style.ForeColor;
                int y=bounds.Y+Math.Max(0,(bounds.Height-textHeight+style.Padding.Top-style.Padding.Bottom)/2);
                var graphicsState=e.Graphics.Save();
                try {
                    e.Graphics.SetClip(Rectangle.Intersect(bounds,e.ClipBounds),System.Drawing.Drawing2D.CombineMode.Intersect);
                    TextRenderer.DrawText(e.Graphics,mainText,font,new Point(bounds.X,y),color,flags);
                    TextRenderer.DrawText(e.Graphics,subscript,subscriptFont,
                        new Point(bounds.X+mainSize.Width,y+textHeight-subscriptSize.Height),color,flags);
                } finally {
                    e.Graphics.Restore(graphicsState);
                }
                e.Handled=true;
            }
        }
        static void Columns(DataGridView grid,params string[] titles){foreach(string title in titles)grid.Columns.Add(title,title);}
        internal static FlowLayoutPanel ActionBar(DockStyle dock) {
            return new FlowLayoutPanel {
                Dock=dock,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Padding=new Padding(8,4,8,4),
                FlowDirection=dock==DockStyle.Bottom?FlowDirection.RightToLeft:FlowDirection.LeftToRight
            };
        }
        internal static Button ActionBarButton(string text,int width) {
            return new Button {Text=text,Size=new Size(width,38)};
        }
        internal static void AddButton(FlowLayoutPanel parent,string text,Action action) {
            var button=ActionBarButton(text,parent.Dock==DockStyle.Top?148:100);
            button.Click+=(s,e)=>action();
            parent.Controls.Add(button);
        }
        static Label Note(string text,int height){return new Label{Dock=DockStyle.Top,Height=height,Padding=new Padding(2,5,2,4),Text=text,ForeColor=Color.FromArgb(65,75,88)};}
        DataGridView ParameterGrid(Panel parent,string note) {
            var grid=Grid(false);Columns(grid,PluginLanguage.Text("参数","Parameter"),PluginLanguage.Text("数值 / 选项","Value / choice"),PluginLanguage.Text("单位","Unit"),PluginLanguage.Text("说明","Description"));
            grid.Columns[0].ReadOnly=true;grid.Columns[2].ReadOnly=true;grid.Columns[3].ReadOnly=true;
            grid.Columns[0].FillWeight=27;grid.Columns[1].FillWeight=24;grid.Columns[2].FillWeight=12;grid.Columns[3].FillWeight=50;
            grid.DefaultCellStyle.WrapMode=DataGridViewTriState.True;
            parent.Controls.Add(grid);if(!String.IsNullOrEmpty(note))parent.Controls.Add(Note(note,57));Watch(grid);return grid;
        }
        void Watch(DataGridView grid){editableGrids.Add(grid);grid.CellValueChanged+=(s,e)=>{if(applying||e.RowIndex<0||e.ColumnIndex<0)return;var material=grid[e.ColumnIndex,e.RowIndex] as MaterialChoiceCell;if(material==null||!material.HandleChoice(this))MarkDirty();};grid.CurrentCellDirtyStateChanged+=(s,e)=>{if(grid.IsCurrentCellDirty)grid.CommitEdit(DataGridViewDataErrorContexts.Commit);};grid.DataError+=(s,e)=>{e.ThrowException=false;status.Text=PluginLanguage.Text("请选择有效选项，或检查输入的数值。","Select a valid option or check the input number.");};}
        void Bind(DataGridViewCell cell,string key,string label,string unit,bool numeric,bool autoInput){fields[key]=new Field{Key=key,Label=label,Unit=unit,Cell=cell,Numeric=numeric,AutoInput=autoInput};}
        void FieldRow(DataGridView grid,string key,string label,object value,string unit,string help,bool autoInput){int row=grid.Rows.Add(label,value,unit,help);Bind(grid.Rows[row].Cells[1],key,label,unit,!(value is string),autoInput);}
        void ChoiceRow(DataGridView grid,string key,string label,string value,string[] values,bool autoInput){int row=grid.Rows.Add(label,value,"—",
            key=="driverRotation"?PluginLanguage.Text("转向从轴外伸端朝箱内观察。","Rotation is viewed from the exposed shaft end toward the housing."):"");Bind(grid.Rows[row].Cells[1],key,label,"",false,autoInput);SetChoices(fields[key],values,value);}
        void SetChoices(Field field,IEnumerable values,string value) {
            var choices=new List<Choice>();foreach(object item in values){string raw=Convert.ToString(item,CultureInfo.InvariantCulture);choices.Add(new Choice{Value=raw,Text=ChoiceLabel(raw)});}
            if(!choices.Any(c=>c.Value==value))choices.Add(new Choice{Value=value,Text=ChoiceLabel(value)});
            var old=field.Cell;var combo=new DesignChoiceCell{DataSource=choices,DisplayMember="Text",ValueMember="Value"};
            old.DataGridView.Rows[old.RowIndex].Cells[old.ColumnIndex]=combo;combo.Value=value;field.Cell=combo;
        }
        static string ChoiceLabel(string value){switch(value){case "浸油润滑":return PluginLanguage.Text("浸油润滑","Oil bath");case "飞溅润滑":return PluginLanguage.Text("飞溅润滑","Splash lubrication");case "油脂润滑":return PluginLanguage.Text("油脂润滑","Grease lubrication");case "spur":return PluginLanguage.Text("直齿圆柱齿轮","Spur gear");case "helical":return PluginLanguage.Text("斜齿圆柱齿轮","Helical gear");case "bending":return PluginLanguage.Text("按齿根弯曲强度设计","Design for tooth-root bending strength");case "contact":return PluginLanguage.Text("按齿面接触强度设计","Design for tooth contact strength");case "clockwise_from_input":return PluginLanguage.Text("主动轮顺时针","Drive gear clockwise");case "counterclockwise_from_input":return PluginLanguage.Text("主动轮逆时针","Drive gear counterclockwise");case "pinion_left_gear_right":return PluginLanguage.Text("主动左旋、从动右旋","Left-hand pinion, right-hand gear");case "pinion_right_gear_left":return PluginLanguage.Text("主动右旋、从动左旋","Right-hand pinion, left-hand gear");case "single":return PluginLanguage.Text("单键","Single key");case "double":return PluginLanguage.Text("双键","Double keys");case "S45":return PluginLanguage.Text("45 钢","Grade 45 steel");case "mid":return PluginLanguage.Text("一般载荷","Normal load");case "best":return PluginLanguage.Text("有利工况","Favorable load");case "worst":return PluginLanguage.Text("不利工况","Unfavorable load");case "manual":return PluginLanguage.Text("人工查图输入","Manual chart entry");case "symmetrical":return PluginLanguage.Text("对称布置","Symmetric layout");default:return value;}}
        void MaterialRow(DataGridView grid,string key,string label,string value,string use,params string[] choices) {
            int row=grid.Rows.Add(label,null,"—",PluginLanguage.Text("可选预设材料，也可自定义。数值请在本页手动填写。","Choose a material or enter your own. Enter the numerical properties on this page."));
            var cell=new MaterialChoiceCell(use,choices,value);
            grid.Rows[row].Cells[1]=cell;
            Bind(cell,key,label,"",false,true);
        }
        void BuildProject(){var table=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,Padding=new Padding(15)};table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,110));table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            Control[] values={projectName,designer,projectNumber,projectDate,notes};string[] labels={PluginLanguage.Text("项目名称","Project name"),PluginLanguage.Text("设计者","Designer"),PluginLanguage.Text("项目编号","Project number"),PluginLanguage.Text("设计日期","Design date"),PluginLanguage.Text("项目备注","Project notes")};for(int i=0;i<values.Length;i++){values[i].Dock=DockStyle.Fill;table.Controls.Add(new Label{Text=labels[i],AutoSize=true,Padding=new Padding(0,5,0,0)},0,i);table.Controls.Add(values[i],1,i);}
            pages[0].Controls.Add(table);pages[0].Controls.Add(Note(PluginLanguage.Text("项目可独立保存和重新打开。先完成工况与方案设计，再校核并生成模型。","Save and reopen projects independently. Complete the operating conditions and design before checking and generating models."),55));}
        void BuildOperating(){var g=ParameterGrid(pages[1],PluginLanguage.Text("自动设计根据目标输出转速选择齿轮、轴、轴承及键。自动选型仅在明确点击按钮时修改方案。使用系数由设计者按工况确认。","Automatic design selects gears, shafts, bearings, and keys for the target speed. It changes the design only when requested. Confirm the service factor for your application."));
            FieldRow(g,"P",PluginLanguage.Text("输入功率","Input power"),1.2,"kW",PluginLanguage.Text("输入轴有效功率","Effective input shaft power"),true);FieldRow(g,"n1",PluginLanguage.Text("输入转速","Input speed"),1450.0,"r/min",PluginLanguage.Text("输入轴转速","Input shaft speed"),true);FieldRow(g,"target_speed",PluginLanguage.Text("目标输出转速","Target output speed"),480.0,"r/min",PluginLanguage.Text("自动选型的目标转速","Speed target for automatic selection"),true);
            FieldRow(g,"eta",PluginLanguage.Text("总效率","Overall efficiency"),0.96,"—",PluginLanguage.Text("输出功率按效率修正","Adjusts output power"),true);FieldRow(g,"lifeYears",PluginLanguage.Text("工作年限","Design life"),8.0,PluginLanguage.Text("年","years"),"",true);FieldRow(g,"daysPerYear",PluginLanguage.Text("每年工作天数","Working days per year"),300.0,PluginLanguage.Text("天/年","days/year"),"",true);FieldRow(g,"hoursPerDay",PluginLanguage.Text("每天工作时间","Working hours per day"),8.0,PluginLanguage.Text("h/天","h/day"),"",true);FieldRow(g,"applicationFactor",PluginLanguage.Text("使用系数 KA","Service factor KA"),1.0,"—",PluginLanguage.Text("人工按工况查取，必须大于0","Look up for the operating conditions. Must be greater than zero."),true);
            FieldRow(g,"speed_tolerance",PluginLanguage.Text("目标转速允许偏差","Target speed tolerance"),0.02,PluginLanguage.Text("比例","Fraction"),PluginLanguage.Text("0.02 表示 2%；用于自动选型","0.02 means 2%. Used for automatic selection."),true);FieldRow(g,"max_center_distance",PluginLanguage.Text("最大中心距","Maximum center distance"),450.0,"mm",PluginLanguage.Text("自动选型的空间约束","Space limit for automatic selection"),true);}
        void BuildGears(){var g=ParameterGrid(pages[2],PluginLanguage.Text("材料许用应力为人工输入的最终值，需包含寿命和安全修正。四个载荷分配系数独立查表填写，默认值不表示已完成查表。","Enter allowable stresses after applying service-life and safety corrections. Look up each load-distribution factor separately."));
            ChoiceRow(g,"gearDesignMethod",PluginLanguage.Text("设计方法","Design method"),"bending",new[]{"bending","contact"},true);ChoiceRow(g,"gearType",PluginLanguage.Text("齿轮类型","Gear type"),"spur",new[]{"spur","helical"},true);
            ChoiceRow(g,"driverRotation",PluginLanguage.Text("主动轮转向","Drive gear rotation"),"clockwise_from_input",new[]{"clockwise_from_input","counterclockwise_from_input"},true);ChoiceRow(g,"helixHand",PluginLanguage.Text("齿轮旋向","Helix hand"),"pinion_left_gear_right",new[]{"pinion_left_gear_right","pinion_right_gear_left"},true);
            string[] keys={"z1","z2","moduleM","pressureAngle","helixAngle","pinionFaceWidth","gearFaceWidth","pinionHardness","gearHardness","contactAllow","gearContactAllow","pinionBendAllow","gearBendAllow","gearPrecisionGrade","dynamicFactorManual","toothFactorH","toothFactorF","contactFaceFactor","bendingFaceFactor"};
            string[] labels={PluginLanguage.Text("小齿轮齿数","Pinion teeth"),PluginLanguage.Text("大齿轮齿数","Gear teeth"),PluginLanguage.Text("法面模数","Normal module"),PluginLanguage.Text("法面压力角","Normal pressure angle"),PluginLanguage.Text("螺旋角","Helix angle"),PluginLanguage.Text("小齿轮齿宽","Pinion face width"),PluginLanguage.Text("大齿轮齿宽","Gear face width"),PluginLanguage.Text("小齿轮硬度","Pinion hardness"),PluginLanguage.Text("大齿轮硬度","Gear hardness"),PluginLanguage.Text("小齿轮许用接触应力","Pinion allowable contact stress"),PluginLanguage.Text("大齿轮许用接触应力","Gear allowable contact stress"),PluginLanguage.Text("小齿轮许用弯曲应力","Pinion allowable bending stress"),PluginLanguage.Text("大齿轮许用弯曲应力","Gear allowable bending stress"),PluginLanguage.Text("齿轮精度等级","Gear accuracy grade"),PluginLanguage.Text("动载系数 Kv","Dynamic factor Kv"),PluginLanguage.Text("接触齿间系数 KHα","Contact transverse factor KHα"),PluginLanguage.Text("弯曲齿间系数 KFα","Bending transverse factor KFα"),PluginLanguage.Text("接触齿向系数 KHβ","Contact face-load factor KHβ"),PluginLanguage.Text("弯曲齿向系数 KFβ","Bending face-load factor KFβ")};
            double[] defaults={17,42,2,20,0,32,24,240,220,600,600,180,180,7,1.2,1,1,1,1};string[] units={PluginLanguage.Text("齿","teeth"),PluginLanguage.Text("齿","teeth"),"mm","°","°","mm","mm","HBW","HBW","MPa","MPa","MPa","MPa",PluginLanguage.Text("级","grade"),"—","—","—","—","—"};
            for(int i=0;i<keys.Length;i++)FieldRow(g,keys[i],labels[i],defaults[i],units[i],"",!(new[]{"z1","z2","moduleM","pinionFaceWidth","gearFaceWidth"}).Contains(keys[i]));
            MaterialRow(g,"pinionGearMaterial",PluginLanguage.Text("小齿轮材料","Pinion material"),"40Cr 调质",MaterialCatalog.Gear,"40Cr 调质","45 正火","20CrMnTi 渗碳后淬火","35SiMn 调质","38SiMnMo 调质");MaterialRow(g,"gearMaterial",PluginLanguage.Text("大齿轮材料","Gear material"),"45 正火",MaterialCatalog.Gear,"45 正火","40Cr 调质","20CrMnTi 渗碳后淬火","HT300 正火","ZG340-640 调质");}
        void BuildResults(){Columns(results,PluginLanguage.Text("计算项目","Calculation item"),PluginLanguage.Text("结果","Result"),PluginLanguage.Text("单位","Unit"));var tabs=new TabControl{Dock=DockStyle.Fill};var summary=new TabPage(PluginLanguage.Text("传动与载荷结果","Transmission and load results"));var process=new TabPage(PluginLanguage.Text("计算过程与依据","Calculations and references"));summary.Controls.Add(results);process.Controls.Add(calculationProcess);tabs.TabPages.Add(summary);tabs.TabPages.Add(process);pages[3].Controls.Add(tabs);pages[3].Controls.Add(Note(PluginLanguage.Text("本页显示最近一次有效计算的结果、公式及校核依据。修改设计参数后须重新计算。","Shows the latest valid results, formulas, and check criteria. Recalculate after changing design parameters."),55));}
        void BuildShafts(){var tabs=new TabControl{Dock=DockStyle.Fill};pages[4].Controls.Add(tabs);pages[4].Controls.Add(Note(PluginLanguage.Text("勾选联动后按当前轴承、齿轮与轴向尺寸链调整相关轴段，计算过程和下方轴向布置结果列出改动；未勾选时保留手工值并逐项校核。键规格按“宽 × 高 × 长”填写。","Linking adjusts shaft segments to bearings, gears, and the axial dimension chain. Review changes in the calculations and axial layout. Enter key sizes as width × height × length."),65));pages[4].Controls.Add(linkedGeometry);linkedGeometry.CheckedChanged+=(s,e)=>{if(!applying)MarkDirty();};
            var supportPage=new TabPage(PluginLanguage.Text("轴承、材料与平键","Bearings, materials, and keys"));var support=new Panel{Dock=DockStyle.Fill};supportPage.Controls.Add(support);tabs.TabPages.Add(supportPage);var g=ParameterGrid(support,PluginLanguage.Text("材料与载荷状态记录到说明书；A0、许用弯扭应力及剪应力采用当前数值，请按材料和工况查取后填写。","Material and load choices appear in the report. Enter A0 and allowable stresses for the actual material and operating conditions."));
            FieldRow(g,"highBearing",PluginLanguage.Text("高速轴轴承","High-speed shaft bearing"),"6202",PluginLanguage.Text("型号","Model"),PluginLanguage.Text("可输入项目轴承目录中的型号","Enter a bearing model from the project catalog"),false);FieldRow(g,"lowBearing",PluginLanguage.Text("低速轴轴承","Low-speed shaft bearing"),"6205",PluginLanguage.Text("型号","Model"),"",false);
            FieldRow(g,"highKey",PluginLanguage.Text("高速轴外伸端键","High-speed shaft-end key"),"5 x 5 x 18","mm",PluginLanguage.Text("宽 × 高 × 长","Width × height × length"),false);FieldRow(g,"lowGearKey",PluginLanguage.Text("低速轴齿轮键","Low-speed gear key"),"6 x 6 x 20","mm","",false);FieldRow(g,"lowOuterKey",PluginLanguage.Text("低速轴外伸端键","Low-speed shaft-end key"),"5 x 5 x 20","mm","",false);
            foreach(string key in new[]{"highKey","lowGearKey","lowOuterKey"}){ChoiceRow(g,key+"Count",fields[key].Label+PluginLanguage.Text("数量","Quantity"),"single",new[]{"single","double"},false);FieldRow(g,key+"PressAllow",fields[key].Label+PluginLanguage.Text("许用挤压应力","Allowable bearing pressure"),100.0,"MPa",PluginLanguage.Text("人工确认","Confirm manually"),true);}
            foreach(string prefix in new[]{"high","low"}){string label=prefix=="high"?PluginLanguage.Text("高速轴","High-speed shaft "):PluginLanguage.Text("低速轴","Low-speed shaft ");MaterialRow(g,prefix+"ShaftMaterial",label+PluginLanguage.Text("材料（说明书）"," material (report)"),"S45",MaterialCatalog.Shaft,"S45");ChoiceRow(g,prefix+"ShaftLoadCondition",label+PluginLanguage.Text("载荷状态（说明书）"," load condition (report)"),"mid",new[]{"mid"},true);FieldRow(g,prefix+"AllowStress",label+PluginLanguage.Text("许用弯扭应力"," allowable combined bending and torsion stress"),60.0,"MPa",PluginLanguage.Text("人工确认","Confirm manually"),true);FieldRow(g,prefix+"TauAllow",label+PluginLanguage.Text("许用剪应力"," allowable shear stress"),35.0,"MPa",PluginLanguage.Text("人工确认","Confirm manually"),true);FieldRow(g,prefix+"ShaftA0",label+PluginLanguage.Text("轴径估算系数 A0"," diameter estimation factor A0"),118.0,"—",PluginLanguage.Text("人工按材料及工况查取","Look up for the material and operating conditions"),true);}
            BuildShaftGrid(tabs,"high",new double[]{12,15,14,19,29,19,14,15},new double[]{24,37,2,6.5,32,6.5,2,17});BuildShaftGrid(tabs,"low",new double[]{25,28,32,25,22,17},new double[]{25,24,10,15,20,33});}
        void BuildShaftGrid(TabControl tabs,string prefix,double[] diameters,double[] lengths){var page=new TabPage(prefix=="high"?PluginLanguage.Text("高速轴 8 段","High-speed shaft — 8 segments"):PluginLanguage.Text("低速轴 6 段","Low-speed shaft — 6 segments"));var g=Grid(false);Columns(g,PluginLanguage.Text("轴段","Segment"),PluginLanguage.Text("直径 / mm","Diameter / mm"),PluginLanguage.Text("长度 / mm","Length / mm"),PluginLanguage.Text("联动说明","Linked dimensions"));g.Columns[0].ReadOnly=true;g.Columns[3].ReadOnly=true;page.Controls.Add(g);tabs.TabPages.Add(page);Watch(g);
            for(int i=0;i<diameters.Length;i++){int segment=i+1;bool bearing=prefix=="high"?(segment==2||segment==8):(segment==1||segment==4);bool gear=prefix=="high"&&segment==5;int row=g.Rows.Add(segment,diameters[i],lengths[i],bearing?PluginLanguage.Text("直径由轴承型号决定","Diameter follows the bearing"):gear?PluginLanguage.Text("直径和长度由齿轮决定","Diameter and length follow the gear"):prefix=="low"&&segment==2?PluginLanguage.Text("长度由大齿轮齿宽决定","Length follows the driven gear width"):PluginLanguage.Text("长度参与轴向尺寸链联动","Length is linked to the axial dimension chain"));
                Bind(g.Rows[row].Cells[1],prefix+"S"+segment+"D",(prefix=="high"?PluginLanguage.Text("高速轴","High-speed shaft "):PluginLanguage.Text("低速轴","Low-speed shaft "))+segment+PluginLanguage.Text("段直径"," segment diameter"),"mm",true,false);Bind(g.Rows[row].Cells[2],prefix+"S"+segment+"L",(prefix=="high"?PluginLanguage.Text("高速轴","High-speed shaft "):PluginLanguage.Text("低速轴","Low-speed shaft "))+segment+PluginLanguage.Text("段长度"," segment length"),"mm",true,false);
                g.Rows[row].Cells[1].ReadOnly=bearing||gear;g.Rows[row].Cells[2].ReadOnly=gear||(prefix=="low"&&segment==2);}}
        void BuildHousing(){var split=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Horizontal,SplitterDistance=280};pages[5].Controls.Add(split);var g=ParameterGrid(split.Panel1,PluginLanguage.Text("轴向内腔、齿轮端面净空和通气器安装尺寸参与当前模型。独立壁厚、底座、筋厚等未接入模板的尺寸不提供独立编辑。","Axial cavity width, gear end clearance, and breather dimensions are used in the model. Independent wall, base, and rib thicknesses are unavailable where the template does not support them."));
            MaterialRow(g,"housingMaterial",PluginLanguage.Text("箱体材料（说明书）","Housing material (report)"),"HT200",MaterialCatalog.Housing,"HT200");ChoiceRow(g,"lubrication",PluginLanguage.Text("润滑方式（联动轴承速度上限）","Lubrication (affects bearing speed limit)"),"浸油润滑",new[]{"浸油润滑","飞溅润滑","油脂润滑"},true);
            FieldRow(g,"housingBottomClearance",PluginLanguage.Text("齿顶到底部净空","Gear tip clearance to floor"),12.0,"mm",PluginLanguage.Text("联动轴心与箱体高度","Sets shaft center and housing height"),true);FieldRow(g,"housingAxialWidth",PluginLanguage.Text("内腔轴向宽度","Axial cavity width"),0.0,"mm",PluginLanguage.Text("0 为自动，正值按输入尺寸布置","Zero selects automatic sizing. A positive value sets the width."),true);FieldRow(g,"housingGearEndClearance",PluginLanguage.Text("齿轮端面最小净空","Minimum gear end clearance"),8.0,"mm","",true);
            FieldRow(g,"ventOffsetX",PluginLanguage.Text("通气器 X 偏移","Breather X offset"),0.0,"mm",PluginLanguage.Text("相对大齿轮轴线","Relative to the driven gear axis"),true);FieldRow(g,"ventOffsetY",PluginLanguage.Text("通气器 Y 偏移","Breather Y offset"),0.0,"mm",PluginLanguage.Text("相对箱体中面","Relative to the housing midplane"),true);FieldRow(g,"ventStandOff",PluginLanguage.Text("通气器座面最小抬高","Minimum breather seat rise"),6.0,"mm","",true);FieldRow(g,"ventGearClearance",PluginLanguage.Text("通气器底端齿顶净空","Clearance from breather tip to gear"),4.0,"mm","",true);
            Columns(layoutResults,PluginLanguage.Text("轴向布置结果","Axial layout results"),PluginLanguage.Text("采用值","Adopted value"),PluginLanguage.Text("单位","Unit"));split.Panel2.Controls.Add(layoutResults);}
        void BuildChecks(){Columns(checks,PluginLanguage.Text("校核项目","Check"),PluginLanguage.Text("计算值","Calculated value"),PluginLanguage.Text("许用 / 期望值","Allowable / target"),PluginLanguage.Text("结论","Status"));pages[6].Controls.Add(checks);pages[6].Controls.Add(conclusion);pages[6].Controls.Add(Note(PluginLanguage.Text("重新计算按当前手动值校核，不主动重新选择齿轮与轴承。初步强度、键压强和轴承寿命校核不替代全轴疲劳、制造公差及三维干涉复核。","Recalculation checks current values. It does not select new gears or bearings. The preliminary checks cover strength, key pressure, and bearing life. Shaft fatigue, tolerances, and interference need separate review."),62));}
        void BuildGeneration(){var actions=new FlowLayoutPanel{Dock=DockStyle.Top,Height=92,WrapContents=true,Padding=new Padding(0,10,0,0)};actions.Controls.Add(exportButton);actions.Controls.Add(generateButton);actions.Controls.Add(reportButton);actions.Controls.Add(openOutput);actions.Controls.Add(openReport);
            pages[7].Controls.Add(generationSummary);pages[7].Controls.Add(Note(PluginLanguage.Text("工程计算采用当前方案。可按直齿或斜齿方案生成独立零件及一级总装；双键方案仍需先改为单键并重新校核。","The current spur or helical design generates separate parts and a one-stage assembly. Use a single key and recalculate before generating a double-key design."),65));pages[7].Controls.Add(outputLocation);pages[7].Controls.Add(actions);pages[7].Controls.Add(advanced);
            advanced.Dock=DockStyle.Top;generateButton.Click+=(s,e)=>PrepareModel(true);exportButton.Click+=(s,e)=>PrepareModel(false);reportButton.Click+=(s,e)=>CreateReport();openOutput.Click+=(s,e)=>OpenPath(outputFolder);openReport.Click+=(s,e)=>OpenPath(reportFile);}
        void SelectPage(int index){if(index<0)return;for(int i=0;i<pages.Length;i++)pages[i].Visible=i==index;heading.Text=(index+1)+" / 8  "+Titles[index];pages[index].BringToFront();}
        void MarkDirty(){dirty=true;modelParametersFile=null;outputFolder=null;reportFile=null;outputLocation.Clear();results.Rows.Clear();checks.Rows.Clear();layoutResults.Rows.Clear();calculationProcess.Clear();generationSummary.Text=PluginLanguage.Text("参数已修改，请重新计算与校核后再准备建模。","Parameters changed. Recalculate and check before preparing the model.");conclusion.Text=PluginLanguage.Text("参数已修改，请重新计算与校核后再生成模型。","Parameters changed. Recalculate and check before generating.");status.Text=PluginLanguage.Text("参数已修改，旧结果已失效。","Parameters changed. Previous results are out of date.");UpdateActions();}
        void UpdateActions(){bool fresh=!dirty&&design!=null;autoButton.Enabled=calculateButton.Enabled=schemaReady&&!busy;generateButton.Enabled=exportButton.Enabled=fresh&&Flag(design,"system_checks_passed")&&!busy;reportButton.Enabled=fresh&&!busy;openOutput.Enabled=!busy&&Directory.Exists(outputFolder);openReport.Enabled=!busy&&File.Exists(reportFile);}
        void SetBusy(bool value,string message){busy=value;content.Enabled=navigation.Enabled=toolbar.Enabled=footer.Enabled=!value;status.Text=message;UpdateActions();status.Update();}
        void LoadSchema(){if(busy||schemaReady)return;RunBridge(new Dictionary<string,object>{{"action","schema"}},PluginLanguage.Text("正在准备设计参数…","Loading design parameters…"),response=>{
            ApplySchema(Map(Get(response,"schema")));
            if(initialProject!=null)LoadProjectSnapshot(initialProject);
            else status.Text=PluginLanguage.Text("设计参数已准备好。填写工况后点击“自动设计方案”。","Parameters are ready. Enter operating conditions and choose Automatic design.");
        });}
        void ApplySchema(Dictionary<string,object> value){schema=value;applying=true;try{var numeric=Map(Get(value,"parameters"));foreach(var item in numeric){Field field;if(!fields.TryGetValue(item.Key,out field))continue;var spec=Map(item.Value);field.ModelApplied=!spec.ContainsKey("model_applied")||Flag(spec,"model_applied");if(!field.ModelApplied){field.Cell.ReadOnly=true;field.Cell.Style.BackColor=Color.Gainsboro;}if(spec.ContainsKey("default")&&dirty&&design==null&&item.Key!="helixAngle")field.Cell.Value=spec["default"];}
                foreach(var item in Map(Get(value,"choices"))){Field field;if(fields.TryGetValue(item.Key,out field)&&!(field.Cell is MaterialChoiceCell))SetChoices(field,Items(item.Value),Convert.ToString(field.Cell.Value,CultureInfo.InvariantCulture));}
                schemaReady=true;}finally{applying=false;}UpdateActions();}
        Dictionary<string,object> CollectParameters(bool automatic){foreach(var grid in editableGrids){grid.EndEdit();}var values=new Dictionary<string,object>();var specs=new Dictionary<string,object>(Map(Get(schema,"parameters")));foreach(var option in Map(Get(schema,"proposal_options")))specs[option.Key]=option.Value;foreach(var item in fields){var f=item.Value;if(!f.ModelApplied||(automatic&&!f.AutoInput)||(!automatic&&(f.Key=="target_speed"||f.Key=="speed_tolerance"||f.Key=="max_center_distance")))continue;
                if(f.Numeric){double number;if(!Double.TryParse(Convert.ToString(f.Cell.Value,CultureInfo.CurrentCulture),NumberStyles.Float,CultureInfo.CurrentCulture,out number)&&!Double.TryParse(Convert.ToString(f.Cell.Value,CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture,out number)||Double.IsNaN(number)||Double.IsInfinity(number))throw new ArgumentException(PluginLanguage.Text("请输入有效数值：","Enter a valid number for ")+f.Label);
                    var spec=Map(Get(specs,f.Key));if(spec.ContainsKey("minimum")&&number<Convert.ToDouble(spec["minimum"])||spec.ContainsKey("maximum")&&number>Convert.ToDouble(spec["maximum"])||spec.ContainsKey("exclusiveMinimum")&&number<=Convert.ToDouble(spec["exclusiveMinimum"]))throw new ArgumentException(f.Label+PluginLanguage.Text("超出允许范围。"," is outside the allowed range."));if(Flag(spec,"integer")&&number!=Math.Truncate(number))throw new ArgumentException(f.Label+PluginLanguage.Text("必须为整数。"," must be an integer."));values[f.Key]=number;
                }else{string text=Convert.ToString(f.Cell.Value,CultureInfo.InvariantCulture);if(String.IsNullOrWhiteSpace(text))throw new ArgumentException(PluginLanguage.Text("请填写：","Enter ")+f.Label);values[f.Key]=text;}}
            values["dynamicFactorMode"]="manual";values["gearLayout"]="symmetrical";return values;}
        Dictionary<string,object> Project(){string name=projectName.Text.Trim();if(name.Length==0||name.Length>120)throw new ArgumentException(PluginLanguage.Text("项目名称需要为 1 至 120 个字符。","Project name must be 1–120 characters."));return new Dictionary<string,object>{{"name",name},{"author",designer.Text.Trim()},{"designer",designer.Text.Trim()},{"number",projectNumber.Text.Trim()},{"date",projectDate.Text.Trim()},{"comment",notes.Text},{"notes",notes.Text}};}
        string WorkFolder(){if(workFolder==null){workFolder=Path.Combine(Generator.ProjectRoot(),"design_projects",DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")+"_"+Guid.NewGuid().ToString("N").Substring(0,6));Directory.CreateDirectory(workFolder);}return workFolder;}
        Dictionary<string,object> Request(string action){return RequestForOutput(action,null);}
        Dictionary<string,object> RequestForOutput(string action,string outputDirectory){var request=new Dictionary<string,object>{{"action",action},{"project",Project()},{"output_dir",outputDirectory??WorkFolder()}};if(design!=null)request["design"]=design;return request;}
        Dictionary<string,object> ComputeRequest(bool automatic){var request=Request(automatic?"auto":"calculate");if(automatic)request.Remove("design");request["parameters"]=CollectParameters(automatic);request["derive_linked_geometry"]=linkedGeometry.Checked;return request;}
        void Compute(bool automatic){if(busy)return;try{if(!schemaReady)throw new InvalidOperationException(PluginLanguage.Text("设计参数尚未准备好，请重新打开设计窗口。","Reopen the design window to load the design parameters."));var request=ComputeRequest(automatic);RunBridge(request,automatic?PluginLanguage.Text("正在自动选择可行方案…","Searching for a feasible design…"):PluginLanguage.Text("正在按当前参数计算与校核…","Calculating and checking current parameters…"),response=>{
            ApplyDesign(Map(Get(response,"design")));
            if(automatic)navigation.SelectedIndex=3;
            status.Text=Flag(design,"system_checks_passed")?PluginLanguage.Text("结果已更新，初步系统校核通过。","Results updated. Preliminary checks passed."):PluginLanguage.Text("结果已更新，请在第 7 步“强度与寿命”查看未通过项。","Results updated. See Strength and service life for failed checks.");
        });}catch(Exception ex){Error(ex);}}
        void ApplyDesign(Dictionary<string,object> value){if(value.Count==0)throw new InvalidOperationException(PluginLanguage.Text("未获得完整设计结果。","The calculation did not return a complete design."));applying=true;try{design=value;foreach(var group in new[]{"inputs","selections"})foreach(var item in Map(Get(value,group))){Field f;if(!fields.TryGetValue(item.Key,out f))continue;var material=f.Cell as MaterialChoiceCell;if(material!=null)material.SetValue(item.Value);else if(f.Cell is DataGridViewComboBoxCell){var cell=(DataGridViewComboBoxCell)f.Cell;var options=(List<Choice>)cell.DataSource;if(!options.Any(c=>c.Value==Convert.ToString(item.Value)))SetChoices(f,options.Select(c=>c.Value).Concat(new[]{Convert.ToString(item.Value)}).ToArray(),Convert.ToString(item.Value));else cell.Value=item.Value;}else f.Cell.Value=item.Value;}
                dirty=false;modelParametersFile=null;outputFolder=null;reportFile=null;outputLocation.Clear();RenderResults();RenderGeneration(null);}finally{applying=false;}UpdateActions();}
        static Dictionary<string,object> Map(object value){return value as Dictionary<string,object>??new Dictionary<string,object>();}
        static object Get(Dictionary<string,object> value,string key){object result;return value!=null&&value.TryGetValue(key,out result)?result:null;}
        static bool Flag(Dictionary<string,object> value,string key){return Object.Equals(Get(value,key),true);}
        static IEnumerable Items(object value){return value as IEnumerable??new object[0];}
        static string Display(object value){if(value==null)return "—";if(value is double||value is float||value is decimal)return Convert.ToDouble(value).ToString("0.####",CultureInfo.CurrentCulture);if(value is bool)return (bool)value?PluginLanguage.Text("满足","Pass"):PluginLanguage.Text("不满足","Fail");if(value is string)return (string)value;if(value is IEnumerable)return String.Join("；",Items(value).Cast<object>().Select(Display).ToArray());return Convert.ToString(value,CultureInfo.CurrentCulture);}
        void RenderResults(){results.Rows.Clear();checks.Rows.Clear();layoutResults.Rows.Clear();var r=Map(Get(design,"results"));string[] keys={"outPower","outSpeed","outTorque","ratio","inputTorque","dPinion","dGear","centerDistance","tangentialForce","pinionAxialForce","gearAxialForce","pitchLineVelocity","effectiveFaceWidth","contactStress","pinionBendStress","gearBendStress","moduleMin","highMinDiameter","lowMinDiameter","requiredBearingLife","highBearingLife","lowBearingLife","highShaftStress","shaftStress","contactLoadFactor","bendingLoadFactor","contactRatio"};
            string[] labels={PluginLanguage.Text("输出功率","Output power"),PluginLanguage.Text("输出转速","Output speed"),PluginLanguage.Text("输出转矩","Output torque"),PluginLanguage.Text("传动比","Ratio"),PluginLanguage.Text("输入转矩","Input torque"),PluginLanguage.Text("小齿轮分度圆直径","Pinion pitch diameter"),PluginLanguage.Text("大齿轮分度圆直径","Gear pitch diameter"),PluginLanguage.Text("中心距","Center distance"),PluginLanguage.Text("啮合切向力","Mesh tangential force"),PluginLanguage.Text("高速轴轴向力","High-speed shaft axial force"),PluginLanguage.Text("低速轴轴向力","Low-speed shaft axial force"),PluginLanguage.Text("节线速度","Pitch-line speed"),PluginLanguage.Text("有效齿宽","Effective face width"),PluginLanguage.Text("齿面接触应力","Tooth contact stress"),PluginLanguage.Text("小齿轮弯曲应力","Pinion bending stress"),PluginLanguage.Text("大齿轮弯曲应力","Gear bending stress"),PluginLanguage.Text("最小可用标准模数","Minimum standard module"),PluginLanguage.Text("高速轴估算最小轴径","Estimated minimum high-speed shaft diameter"),PluginLanguage.Text("低速轴估算最小轴径","Estimated minimum low-speed shaft diameter"),PluginLanguage.Text("要求轴承寿命","Required bearing life"),PluginLanguage.Text("高速轴承寿命","High-speed bearing life"),PluginLanguage.Text("低速轴承寿命","Low-speed bearing life"),PluginLanguage.Text("高速轴弯扭应力","High-speed shaft combined stress"),PluginLanguage.Text("低速轴弯扭应力","Low-speed shaft combined stress"),PluginLanguage.Text("接触载荷系数 KH","Contact load factor KH"),PluginLanguage.Text("弯曲载荷系数 KF","Bending load factor KF"),PluginLanguage.Text("端面重合度","Transverse contact ratio")};
            string[] units={"kW","r/min","N·mm","—","N·mm","mm","mm","mm","N","N","N","m/s","mm","MPa","MPa","MPa","mm","mm","mm","h","h","h","MPa","MPa","—","—","—"};for(int i=0;i<keys.Length;i++)if(r.ContainsKey(keys[i]))results.Rows.Add(labels[i],Display(r[keys[i]]),units[i]);
            foreach(var item in Map(Get(design,"checks"))){var check=Map(item.Value);string name=CheckLabel(item.Key);string unit=item.Key.Contains("bearing_life")?" h":item.Key.Contains("strength")||item.Key.Contains("bending")||item.Key.Contains("pressure")?" MPa":item.Key=="center_distance"||item.Key=="design_module"?" mm":"";object limit=Get(check,"limit")??Get(check,"minimum")??Get(check,"limits");int row=checks.Rows.Add(name,Display(Get(check,"value"))+unit,Display(limit)+unit,Flag(check,"passed")?PluginLanguage.Text("满足","Pass"):PluginLanguage.Text("不满足 / 待复核","Fail / review"));checks.Rows[row].Cells[3].Style.ForeColor=Flag(check,"passed")?Color.DarkGreen:Color.Firebrick;}
            var layout=Map(Get(design,"axial_layout"));string[] lk={"inner_width","recommended_inner_width","outer_width","mesh_center_y","gear_positive_clearance","gear_negative_clearance","sleeve_length","oil_ring_length"};string[] ll={PluginLanguage.Text("采用内腔轴向宽度","Adopted axial cavity width"),PluginLanguage.Text("建议最小内腔宽度","Recommended minimum cavity width"),PluginLanguage.Text("轴承凸台总宽","Overall bearing boss width"),PluginLanguage.Text("啮合中心 Y","Mesh center Y"),PluginLanguage.Text("正向齿轮端面净空","Positive-end gear clearance"),PluginLanguage.Text("负向齿轮端面净空","Negative-end gear clearance"),PluginLanguage.Text("轴套长度","Sleeve length"),PluginLanguage.Text("挡油环厚度","Oil retaining ring thickness")};for(int i=0;i<lk.Length;i++)if(layout.ContainsKey(lk[i]))layoutResults.Rows.Add(ll[i],Display(layout[lk[i]]),"mm");
            foreach(object item in Items(Get(design,"geometry_linkage"))){var change=Map(item);layoutResults.Rows.Add(LinkedFieldLabel(Convert.ToString(Get(change,"field"))),Display(Get(change,"before"))+" → "+Display(Get(change,"after")),"mm");}
            var conclusionText=PluginLanguage.English
                ? (Flag(design,"system_checks_passed")?"Preliminary checks passed.":"Some checks need review. See the results table.")
                : Display(Get(design,"designConclusion"))+System.Environment.NewLine+"布置提示："+Display(Get(layout,"warnings"));
            conclusion.Text=conclusionText+System.Environment.NewLine+PluginLanguage.Text("仍需人工复核：材料与系数依据、全轴疲劳、装配干涉及制造公差。","Review material and factor assumptions, shaft fatigue, assembly interference, and manufacturing tolerances.");RenderCalculationProcess();}
        string LinkedFieldLabel(string key){Field field;if(fields.TryGetValue(key,out field))return field.Label+(key.EndsWith("D")?PluginLanguage.Text("直径","Diameter"):key.EndsWith("L")?PluginLanguage.Text("长度","Length"):"");return PluginLanguage.Text("轴段联动尺寸","Linked shaft dimensions");}
        void RenderCalculationProcess(){var text=new StringBuilder();var selection=Map(Get(design,"automatic_selection"));if(selection.Count>0)text.AppendLine(PluginLanguage.Text("自动选型依据","Automatic selection criteria")).AppendLine(PluginLanguage.Text("按目标转速及当前工况搜索齿轮与轴系组合；检查齿轮组合 ","Searches gear and shaft combinations for the target speed and operating conditions. Gear combinations checked: ")+Display(Get(selection,"gear_combinations"))+PluginLanguage.Text(" 组，轴系尝试 ",". Shaft attempts: ")+Display(Get(selection,"shaft_trials"))+PluginLanguage.Text(" 次。",".")).AppendLine();
            if(PluginLanguage.English) {
                var result=Map(Get(design,"results"));
                text.AppendLine("Transmission and loads")
                    .AppendLine("i = z2/z1 = "+Display(Get(result,"ratio")))
                    .AppendLine("n2 = n1/i = "+Display(Get(result,"outSpeed"))+" r/min")
                    .AppendLine("a = (d1 + d2)/2 = "+Display(Get(result,"centerDistance"))+" mm")
                    .AppendLine("Ft = 2T1/d1 = "+Display(Get(result,"tangentialForce"))+" N")
                    .AppendLine("Tooth contact stress = "+Display(Get(result,"contactStress"))+" MPa").AppendLine();
                foreach(var entry in Map(Get(design,"checks"))) {
                    var check=Map(entry.Value);
                    text.AppendLine(CheckLabel(entry.Key)+": "+(Flag(check,"passed")?"Pass":"Review"));
                }
            } else foreach(object item in Items(Get(design,"calculation_steps"))){var step=Map(item);text.AppendLine(Display(Get(step,"title"))).AppendLine(Display(Get(step,"text"))).AppendLine();}
            var linkage=Items(Get(design,"geometry_linkage")).Cast<object>().ToArray();if(linkage.Length>0){text.AppendLine(PluginLanguage.Text("轴段尺寸联动（修改前 → 实际采用）","Linked shaft dimensions (entered → adopted)"));foreach(object item in linkage){var change=Map(item);text.AppendLine(LinkedFieldLabel(Convert.ToString(Get(change,"field")))+": "+Display(Get(change,"before"))+" → "+Display(Get(change,"after"))+" mm"+(PluginLanguage.English?"":"；"+Display(Get(change,"reason"))));}text.AppendLine();}
            if(!PluginLanguage.English) {
                text.AppendLine("结构及适用条件");foreach(var item in Map(Get(design,"checks"))){var check=Map(item.Value);string note=Convert.ToString(Get(check,"note"));var messages=Items(Get(check,"messages")).Cast<object>().Select(Display).Where(x=>!String.IsNullOrWhiteSpace(x)).ToArray();if(!String.IsNullOrWhiteSpace(note)||messages.Length>0){text.Append(CheckLabel(item.Key)).Append("：").AppendLine(Flag(check,"passed")?"满足当前初步校核条件":"未通过 / 待复核");if(!String.IsNullOrWhiteSpace(note))text.AppendLine(note);foreach(string message in messages)text.AppendLine(message);text.AppendLine();}}
            }
            text.AppendLine(PluginLanguage.Text("后续人工复核","Further engineering review")).AppendLine(PluginLanguage.Text("材料许用值及系数依据、全轴疲劳、装配干涉与制造公差。初步系统校核通过后仍需完成这些复核。","Review allowable material values, load factors, shaft fatigue, assembly interference, and manufacturing tolerances."));calculationProcess.Text=text.ToString();calculationProcess.SelectionStart=0;}
        void RenderGeneration(Dictionary<string,object> response){var text=new StringBuilder();text.AppendLine(PluginLanguage.Text("当前建模方案","Current modeling plan"));text.AppendLine(Flag(design,"system_checks_passed")?PluginLanguage.Text("初步系统校核通过。","Preliminary system checks passed."):PluginLanguage.Text("存在未通过项目，请先查看强度与寿命页。","Some checks failed. See Strength and service life."));
            var p=Map(Get(design,"inputs"));var s=Map(Get(design,"selections"));var r=Map(Get(design,"results"));text.AppendLine(PluginLanguage.Text("齿轮：","Gears: ")+ChoiceLabel(Convert.ToString(Get(s,"gearType")))+PluginLanguage.Text("；齿数 ",", teeth ")+Display(Get(p,"z1"))+" / "+Display(Get(p,"z2"))+PluginLanguage.Text("；模数 ",", module ")+Display(Get(p,"moduleM"))+PluginLanguage.Text(" mm；中心距 "," mm, center distance ")+Display(Get(r,"centerDistance"))+" mm。");text.AppendLine(PluginLanguage.Text("轴承：高速轴 ","Bearings: high-speed shaft ")+Display(Get(s,"highBearing"))+PluginLanguage.Text("；低速轴 ",", low-speed shaft ")+Display(Get(s,"lowBearing"))+"。");
            var adjustments=Items(Get(response,"design_adjustments")??Get(design,"native_geometry_adjustments")).Cast<object>().ToArray();if(adjustments.Length>0){text.AppendLine().AppendLine(PluginLanguage.Text("为当前轴径采用的建模尺寸调整","Model adjustments for the current shaft diameters"));foreach(object adjustment in adjustments)text.AppendLine(Display(Get(Map(adjustment),"message")));}
            if(!String.IsNullOrEmpty(modelParametersFile))text.AppendLine().AppendLine(PluginLanguage.Text("已保存建模方案：","Saved modeling plan:")).AppendLine(modelParametersFile);text.AppendLine().AppendLine(PluginLanguage.Text("设计项目目录：","Design project folder:")).AppendLine(workFolder??PluginLanguage.Text("保存方案后显示","Shown after saving the plan"));
            if(File.Exists(reportFile))text.AppendLine().AppendLine(PluginLanguage.Text("设计说明书：","Design report:")).AppendLine(reportFile);generationSummary.Text=text.ToString();}
        static string CheckLabel(string key){switch(key){case "contact_strength":return PluginLanguage.Text("齿面接触强度","Tooth contact strength");case "pinion_bending":return PluginLanguage.Text("小齿轮齿根弯曲强度","Pinion tooth-root bending strength");case "gear_bending":return PluginLanguage.Text("大齿轮齿根弯曲强度","Gear tooth-root bending strength");case "center_distance":return PluginLanguage.Text("中心距范围","Center distance range");case "design_module":return PluginLanguage.Text("模数强度条件","Module strength criterion");case "coefficient_domain":return PluginLanguage.Text("计算系数适用范围","Calculation factor applicability");case "high_shaft_strength":return PluginLanguage.Text("高速轴齿轮截面强度","High-speed shaft strength at gear section");case "low_shaft_strength":return PluginLanguage.Text("低速轴齿轮截面强度","Low-speed shaft strength at gear section");case "high_bearing_life":return PluginLanguage.Text("高速轴承寿命","High-speed bearing life");case "low_bearing_life":return PluginLanguage.Text("低速轴承寿命","Low-speed bearing life");case "highKey_pressure":return PluginLanguage.Text("高速轴外伸端键挤压强度","High-speed shaft-end key bearing strength");case "lowGearKey_pressure":return PluginLanguage.Text("低速轴齿轮键挤压强度","Low-speed gear key bearing strength");case "lowOuterKey_pressure":return PluginLanguage.Text("低速轴外伸端键挤压强度","Low-speed shaft-end key bearing strength");case "basic_geometry":return PluginLanguage.Text("轴承、键及轮缘基本尺寸","Bearing, key, and gear rim dimensions");default:return PluginLanguage.Text("结构与适用条件校核","Structural and applicability checks");}}
        void RunBridge(Dictionary<string,object> request,string message,Action<Dictionary<string,object>> completed){if(busy)return;SetBusy(true,message);var worker=new BackgroundWorker();worker.DoWork+=(s,e)=>e.Result=bridge(request);worker.RunWorkerCompleted+=(s,e)=>{SetBusy(false,PluginLanguage.Text("操作完成。","Done."));try{if(e.Error!=null)throw e.Error;var response=(Dictionary<string,object>)e.Result;if(!Flag(response,"ok"))throw new InvalidOperationException(Display(Get(response,"error")));completed(response);}catch(Exception ex){Error(ex);}finally{worker.Dispose();UpdateActions();}};worker.RunWorkerAsync();}
        void RequireCurrent(){foreach(var grid in editableGrids)grid.EndEdit();if(dirty||design==null)throw new InvalidOperationException(PluginLanguage.Text("参数已更改或尚未计算，请先重新计算与校核。","Recalculate and check the design first."));}
        void PrepareModel(bool generate){if(busy)return;try{RequireCurrent();if(!Flag(design,"system_checks_passed"))throw new InvalidOperationException(PluginLanguage.Text("当前方案存在未通过的系统校核，不能生成模型。","Resolve failed system checks before generating the model."));string modelRoot=null;
            if(generate) {
                if(app==null)throw new InvalidOperationException(PluginLanguage.Text("请打开 SolidWorks 2024 后重新打开设计窗口以生成原生模型。","Open SOLIDWORKS 2024 and reopen the design window to generate models."));
                modelRoot=Generator.ChooseOutputDirectory(this,PluginLanguage.Text("选择模型保存目录。零件和总装会保存在新的子文件夹中。","Choose where to save the model. Parts and assembly will be saved in a new subfolder."),Path.Combine(Generator.ProjectRoot(),"output"));
                if(modelRoot==null)return;
            }
            RunBridge(Request("export"),PluginLanguage.Text("正在保存已校核方案并准备建模…","Saving the checked design and preparing the model…"),response=>{string path=Convert.ToString(Get(response,"model_parameters_file"));if(String.IsNullOrWhiteSpace(path)||!File.Exists(path))throw new InvalidOperationException(PluginLanguage.Text("未获得可用的模型方案，请重新保存方案。","Could not load a modeling plan. Save the plan again."));Generator.Validate(json.Deserialize<Parameters>(File.ReadAllText(path)));ApplyDesign(Map(Get(response,"design")));modelParametersFile=path;RenderGeneration(response);status.Text=PluginLanguage.Text("建模方案已保存，采用尺寸见本页说明。","Modeling plan saved. This page shows the adopted dimensions.");navigation.SelectedIndex=7;if(generate)GenerateNative(modelRoot);});}catch(Exception ex){Error(ex);}}
        bool closeAfterGeneration;
        void GenerateNative(string modelRoot){RequireCurrent();string path=modelParametersFile;
            bool addMates=true;
            if(advanced.Checked){using(var editor=new ParameterEditor(path)){if(editor.ShowDialog(this)!=DialogResult.OK)return;path=editor.SnapshotPath;addMates=editor.AddAssemblyMates;}Generator.Validate(json.Deserialize<Parameters>(File.ReadAllText(path)));}
            SetBusy(true,PluginLanguage.Text("正在 SOLIDWORKS 中创建原生零件和总装，请等待完成…","Generating native SOLIDWORKS parts and assembly…"));
            try {
                outputFolder=Generator.Generate(app,path,modelRoot,addMates);
                outputLocation.Text=outputFolder;navigation.SelectedIndex=7;
                status.Text=PluginLanguage.Text("原生模型已生成，可打开模型目录查看零件与总装。","Native models created. Open the model folder to view them.");
            } catch(OperationCanceledException ex) {
                status.Text=ex.Message;
            } finally {
                SetBusy(false,status.Text);
                if(closeAfterGeneration) {closeAfterGeneration=false;BeginInvoke((Action)Close);}
            }
        }
        void CreateReport(){if(busy)return;try{RequireCurrent();
            string root=Generator.ChooseOutputDirectory(this,PluginLanguage.Text("选择说明书保存目录。说明书和插图会保存在新的子文件夹中。","Choose where to save the design report and illustrations."),Path.Combine(Generator.ProjectRoot(),"design_projects"));
            if(root==null)return;
            RunBridge(RequestForOutput("report",Generator.ReportOutputDirectory(root)),PluginLanguage.Text("正在编写设计说明书…","Generating the design report…"),response=>{reportFile=Convert.ToString(Get(response,"report_file"));if(!File.Exists(reportFile))throw new InvalidOperationException(PluginLanguage.Text("未获得可用的设计说明书。","Could not find the design report."));RenderGeneration(null);status.Text=PluginLanguage.Text("设计说明书已生成，可点击“打开说明书”。","Design report created. Choose Open report to view it.");});}catch(Exception ex){Error(ex);}}
        Dictionary<string,object> DraftDesign(){var draft=design==null?new Dictionary<string,object>():json.Deserialize<Dictionary<string,object>>(json.Serialize(design));var inputs=Map(Get(draft,"inputs"));var selections=Map(Get(draft,"selections"));foreach(var item in CollectParameters(false)){Field field;if(fields.TryGetValue(item.Key,out field)&&!field.Numeric)selections[item.Key]=item.Value;else inputs[item.Key]=item.Value;}draft["inputs"]=inputs;draft["selections"]=selections;if(dirty){foreach(string key in new[]{"results","factors","checks","axial_layout","gear_operating"})draft.Remove(key);draft["system_checks_passed"]=false;draft["calculation_stale"]=true;}return draft;}
        void SaveProject(){try{var snapshot=new Dictionary<string,object>{{"format","reducer_design_project"},{"version",1},{"schema_version",1},{"project",Project()},{"design",DraftDesign()},{"derive_linked_geometry",linkedGeometry.Checked},{"requirements",new Dictionary<string,object>{{"target_speed",fields["target_speed"].Cell.Value},{"speed_tolerance",fields["speed_tolerance"].Cell.Value},{"max_center_distance",fields["max_center_distance"].Cell.Value}}}};using(var dialog=new SaveFileDialog{Title=PluginLanguage.Text("保存设计项目","Save design project"),Filter=PluginLanguage.Text("减速器设计项目 (*.json)|*.json","Reducer design project (*.json)|*.json"),FileName=PluginLanguage.Text("减速器设计项目.json","Reducer_design_project.json")})if(dialog.ShowDialog(this)==DialogResult.OK){File.WriteAllText(dialog.FileName,json.Serialize(snapshot));status.Text=PluginLanguage.Text("项目已保存。","Project saved.");}}catch(Exception ex){Error(ex);}}
        void LoadProjectSnapshot(Dictionary<string,object> snapshot){var loaded=Map(Get(snapshot,"design"));if(loaded.Count==0&&snapshot.ContainsKey("inputs"))loaded=snapshot;if(!loaded.ContainsKey("inputs"))throw new ArgumentException(PluginLanguage.Text("该文件没有可读取的设计方案。","This file does not contain a readable design."));var project=Map(Get(snapshot,"project"));if(project.Count==0)project=Map(Get(loaded,"projectInfo"));string name=Convert.ToString(Get(project,"name"));if(!String.IsNullOrWhiteSpace(name))projectName.Text=name;designer.Text=Convert.ToString(Get(project,"author")??Get(project,"designer"));projectNumber.Text=Convert.ToString(Get(project,"number"));projectDate.Text=Convert.ToString(Get(project,"date"));notes.Text=Convert.ToString(Get(project,"comment")??Get(project,"notes"));ApplyDesign(loaded);applying=true;try{linkedGeometry.Checked=!snapshot.ContainsKey("derive_linked_geometry")||Flag(snapshot,"derive_linked_geometry");foreach(var item in Map(Get(snapshot,"requirements")))if(fields.ContainsKey(item.Key))fields[item.Key].Cell.Value=item.Value;}finally{applying=false;}workFolder=null;MarkDirty();status.Text=PluginLanguage.Text("项目已载入，请按当前参数重新校核后再生成模型。","Project loaded. Recalculate and check before generating models.");navigation.SelectedIndex=1;}
        void OpenProject(){try{using(var dialog=new OpenFileDialog{Title=PluginLanguage.Text("打开设计项目","Open design project"),Filter=PluginLanguage.Text("减速器设计项目 (*.json)|*.json","Reducer design project (*.json)|*.json")})if(dialog.ShowDialog(this)==DialogResult.OK)LoadProjectSnapshot(json.Deserialize<Dictionary<string,object>>(File.ReadAllText(dialog.FileName)));}catch(Exception ex){Error(ex);}}
        internal static void ShowReferences(Form owner,Action<Exception> onError) {
            try {
                using(var dialog=CreateReferenceDialog(owner.Font))dialog.ShowDialog(owner);
            } catch(Exception error) {onError(error);}
        }

        static Form CreateReferenceDialog(Font font) {
            var dialog=new Form{Text=PluginLanguage.Text("设计参考图表","Reference charts"),Font=font,ClientSize=new Size(1560,750),
                MinimumSize=new Size(840,440),StartPosition=FormStartPosition.CenterParent};
            try {
                ToolbarIcons.ApplyWindowIcon(dialog);
                dialog.SuspendLayout();
                var tabs=new TabControl{Dock=DockStyle.Fill,Multiline=true};
                dialog.Controls.Add(tabs);
                string root=Generator.ProjectRoot();
                string[] files={"kv-textbook-chart.png","gear-load-table-10-3.png","gear-load-table-10-4.png",
                    "gear-load-table-10-4-continuation.jpg","kfbeta-textbook-chart.png","reducer.jpg"};
                string[] labels={PluginLanguage.Text("动载系数 Kᵥ","Dynamic factor Kᵥ"),PluginLanguage.Text("齿间载荷分配","Transverse load distribution"),PluginLanguage.Text("接触齿向载荷分配","Contact face-load distribution"),PluginLanguage.Text("接触齿向载荷续表","Contact face-load distribution, continued"),PluginLanguage.Text("弯曲齿向载荷分配","Bending face-load distribution"),PluginLanguage.Text("减速器轴系布置","Reducer shaft layout")};
                for(int i=0;i<files.Length;i++)
                    AddReferenceImage(tabs,labels[i],Path.Combine(root,"images",files[i]),false);
                AddReferenceImage(tabs,PluginLanguage.Text("齿轮材料","Gear materials"),Path.Combine(root,"images","齿轮材料.png"),true);
                AddReferenceImage(tabs,PluginLanguage.Text("轴的常用材料及其主要力学性能","Common shaft materials and mechanical properties"),Path.Combine(root,"images","material_props.jpg"),true);
                AddReferenceImage(tabs,PluginLanguage.Text("轴材料计算参数","Shaft material calculation parameters"),Path.Combine(root,"images","shaft-material-table-15-3.png"),true);
                dialog.AutoScaleDimensions=new SizeF(96,96);
                dialog.AutoScaleMode=AutoScaleMode.Dpi;
                dialog.Load+=(s,e)=>{
                    Rectangle area=Screen.FromControl(dialog).WorkingArea;
                    var size=new Size(Math.Min(dialog.Width,area.Width*94/100),Math.Min(dialog.Height,area.Height*89/100));
                    dialog.MinimumSize=new Size(Math.Min(dialog.MinimumSize.Width,size.Width),Math.Min(dialog.MinimumSize.Height,size.Height));
                    dialog.Size=size;
                    dialog.Location=new Point(area.Left+(area.Width-size.Width)/2,area.Top+(area.Height-size.Height)/2);
                };
                dialog.ResumeLayout(false);
                return dialog;
            } catch {
                dialog.Dispose();
                throw;
            }
        }
        static void AddReferenceImage(TabControl tabs,string title,string path,bool scroll) {
            if(!File.Exists(path))return;
            var page=new TabPage(title);
            tabs.TabPages.Add(page);
            var picture=new PictureBox{SizeMode=PictureBoxSizeMode.Zoom};
            using(var source=Image.FromFile(path))picture.Image=new Bitmap(source);
            Image image=picture.Image;
            picture.Disposed+=(s,e)=>image.Dispose();
            if(!scroll) {
                picture.Dock=DockStyle.Fill;
                page.Controls.Add(picture);
                return;
            }

            var viewport=new Panel{Dock=DockStyle.Fill,AutoScroll=true,BackColor=Color.White};
            page.Controls.Add(viewport);
            viewport.Controls.Add(picture);
            EventHandler fit=(s,e)=>{
                const int minimumWidth=1200;
                const int sideMargin=12;
                double aspect=(double)image.Height/image.Width;
                int availableWidth=viewport.Width;
                int width=Math.Min(image.Width,Math.Max(minimumWidth,availableWidth-sideMargin*2));
                if(Math.Round(width*aspect)>viewport.Height) {
                    availableWidth=Math.Max(0,availableWidth-SystemInformation.VerticalScrollBarWidth);
                    width=Math.Min(image.Width,Math.Max(minimumWidth,availableWidth-sideMargin*2));
                }
                int height=(int)Math.Round(width*aspect);
                viewport.SuspendLayout();
                try {
                    viewport.AutoScrollMinSize=new Size(width,height);
                    Point offset=viewport.AutoScrollPosition;
                    picture.Bounds=new Rectangle(
                        Math.Max(0,(availableWidth-width)/2)+offset.X,
                        Math.Max(0,(viewport.Height-height)/2)+offset.Y,
                        width,height);
                } finally {viewport.ResumeLayout();}
            };
            viewport.SizeChanged+=fit;
            fit(viewport,EventArgs.Empty);
        }
        void OpenPath(string path){try{if(String.IsNullOrEmpty(path)||(!File.Exists(path)&&!Directory.Exists(path)))throw new FileNotFoundException(PluginLanguage.Text("结果文件尚未生成或已被移动。","The output file is missing or has been moved."));Process.Start(new ProcessStartInfo(path){UseShellExecute=true});}catch(Exception ex){Error(ex);}}
        void Error(Exception error){status.Text=PluginLanguage.Text("操作未完成：","Operation incomplete: ")+PluginLanguage.ErrorText(error.Message);MessageBox.Show(this,PluginLanguage.ErrorText(error.Message),PluginLanguage.Text("减速器设计","Reducer Design"),MessageBoxButtons.OK,MessageBoxIcon.Information);}
    }

    internal class DesignChoiceCell : DataGridViewComboBoxCell {
        public DesignChoiceCell(){FlatStyle=FlatStyle.Flat;}

        protected override void Paint(Graphics graphics,Rectangle clipBounds,Rectangle cellBounds,int rowIndex,
            DataGridViewElementStates state,object value,object formattedValue,string errorText,
            DataGridViewCellStyle style,DataGridViewAdvancedBorderStyle borderStyle,DataGridViewPaintParts parts) {
            bool current=DataGridView!=null&&DataGridView.CurrentCellAddress==new Point(ColumnIndex,rowIndex);
            bool drawArrow=(parts&DataGridViewPaintParts.ContentBackground)!=0&&DataGridView!=null&&
                DisplayStyle!=DataGridViewComboBoxDisplayStyle.Nothing&&(!DisplayStyleForCurrentCellOnly||current)&&
                (!current||DataGridView.EditingControl==null)&&FlatStyle==FlatStyle.Flat;
            if(!drawArrow) {
                base.Paint(graphics,clipBounds,cellBounds,rowIndex,state,value,formattedValue,errorText,style,borderStyle,parts);
                return;
            }

            // Match the flat WinForms button bounds so its mouse hit area and text spacing stay aligned.
            Rectangle borders=BorderWidths(borderStyle);
            bool rtl=DataGridView.RightToLeft==RightToLeft.Yes;
            int contentWidth=cellBounds.Width-borders.Right-style.Padding.Horizontal;
            int contentHeight=cellBounds.Height-borders.Bottom-style.Padding.Vertical;
            int textHeight=TextRenderer.MeasureText(graphics," ",style.Font,Size.Empty,TextFormatFlags.Default).Height;
            int buttonWidth=Math.Min(SystemInformation.HorizontalScrollBarThumbWidth,contentWidth-7);
            int buttonHeight=Math.Min(textHeight+4,contentHeight-2);
            if(buttonWidth<7||buttonHeight<5) {
                base.Paint(graphics,clipBounds,cellBounds,rowIndex,state,value,formattedValue,errorText,style,borderStyle,parts);
                return;
            }

            int x=rtl ? cellBounds.Left+borders.X+style.Padding.Right+1
                : cellBounds.Right-(borders.Right-borders.X)-style.Padding.Right-buttonWidth-1;
            var button=new Rectangle(x,cellBounds.Top+borders.Y+style.Padding.Top+1,buttonWidth,buttonHeight);
            base.Paint(graphics,clipBounds,cellBounds,rowIndex,state,value,formattedValue,errorText,style,borderStyle,
                parts&~DataGridViewPaintParts.ContentBackground);
            int width=Math.Min(button.Width-4,Math.Max(9,textHeight*3/5));
            int height=Math.Min(button.Height-2,(width+1)/2);
            int left=button.Left+(button.Width-width)/2;
            int top=button.Top+(button.Height-height)/2;
            graphics.FillRectangle(SystemBrushes.Control,Rectangle.Intersect(button,clipBounds));
            var graphicsState=graphics.Save();
            try {
                graphics.SetClip(Rectangle.Intersect(button,clipBounds),System.Drawing.Drawing2D.CombineMode.Intersect);
                graphics.FillPolygon(SystemBrushes.ControlText,new[]{
                    new Point(left,top),new Point(left+width,top),new Point(left+width/2,top+height)
                });
            } finally {graphics.Restore(graphicsState);}
        }
    }
}
