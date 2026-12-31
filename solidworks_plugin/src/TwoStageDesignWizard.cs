using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;

namespace ReducerSW {
    // Both gear stages use the same offline calculation method.
    // CAD creation starts only after the current design and native geometry pass.
    public sealed class TwoStageDesignWizard : Form {
        sealed class Field {public DataGridViewCell Cell;public bool Numeric;}
        sealed class GearTypeChoice { public string Id {get;set;} public string Label {get;set;} }
        readonly SldWorks app;
        readonly Func<Dictionary<string,object>,Dictionary<string,object>> bridge;
        readonly JavaScriptSerializer json=new JavaScriptSerializer{MaxJsonLength=Int32.MaxValue,RecursionLimit=128};
        readonly Dictionary<string,Field> fields=new Dictionary<string,Field>();
        readonly List<DataGridView> inputs=new List<DataGridView>();
        readonly Panel[] pages=new Panel[8];
        readonly ListBox navigation=new ListBox{Dock=DockStyle.Fill,BorderStyle=BorderStyle.None,IntegralHeight=false,ItemHeight=44};
        readonly Panel content=new Panel{Dock=DockStyle.Fill};
        readonly Label heading=new Label{Dock=DockStyle.Top,Height=52,Padding=new Padding(14,10,0,0),Font=new Font("Microsoft YaHei UI",15,FontStyle.Bold)};
        readonly Label status=new Label{Dock=DockStyle.Bottom,Height=43,Padding=new Padding(12,9,12,3),BackColor=Color.FromArgb(235,241,247)};
        readonly FlowLayoutPanel toolbar=DesignWizard.ActionBar(DockStyle.Top);
        readonly FlowLayoutPanel footer=DesignWizard.ActionBar(DockStyle.Bottom);
        readonly TextBox projectName=new TextBox{Text=PluginLanguage.Text("二级圆柱齿轮减速器设计","Two-stage cylindrical gear reducer")},designer=new TextBox(),projectNumber=new TextBox(),notes=new TextBox{Multiline=true,Height=105,ScrollBars=ScrollBars.Vertical};
        readonly TextBox highSummary=ReadOnlyText(),lowSummary=ReadOnlyText(),steps=ReadOnlyText(),generationSummary=ReadOnlyText();
        readonly DataGridView shaftResults=Grid(true),checks=Grid(true);
        readonly Button autoButton=DesignWizard.ActionBarButton(PluginLanguage.Text("自动分配齿数","Allocate tooth counts"),148);
        readonly Button calculateButton=DesignWizard.ActionBarButton(PluginLanguage.Text("重新计算与校核","Recalculate and check"),148);
        readonly Button exportButton=new Button{Text=PluginLanguage.Text("保存建模方案","Save modeling plan"),Width=130,Height=32};
        readonly Button generateButton=new Button{Text=PluginLanguage.Text("生成 SOLIDWORKS 模型","Generate SOLIDWORKS model"),Width=205,Height=32};
        readonly Button reportButton=new Button{Text=PluginLanguage.Text("生成设计说明书","Create design report"),Width=145,Height=32};
        readonly CheckBox addMates=ParameterEditor.CreateMateOption(DockStyle.Top);
        readonly Button openOutput=new Button{Text=PluginLanguage.Text("打开模型目录","Open model folder"),Width=130,Height=32};
        readonly Button openReport=new Button{Text=PluginLanguage.Text("打开说明书","Open report"),Width=115,Height=32};
        Dictionary<string,object> design;
        bool applying,dirty=true,busy;
        string workFolder,modelFile,outputFolder,reportFile;
        static readonly string[] Titles={PluginLanguage.Text("项目信息","Project"),PluginLanguage.Text("工况输入","Operating conditions"),PluginLanguage.Text("传动比分配","Ratio allocation"),PluginLanguage.Text("高速级齿轮","High-stage gears"),PluginLanguage.Text("低速级齿轮","Low-stage gears"),PluginLanguage.Text("三轴与轴承","Shafts and bearings"),PluginLanguage.Text("计算与校核","Calculations and checks"),PluginLanguage.Text("模型与说明书","Models and report")};

        readonly Dictionary<string,object> initialProject;
        public TwoStageDesignWizard(SldWorks application):this(application,DesignBridge.Call) {}
        public TwoStageDesignWizard(SldWorks application,Dictionary<string,object> project):this(application) {initialProject=project;}
        internal TwoStageDesignWizard(SldWorks application,Func<Dictionary<string,object>,Dictionary<string,object>> call) {
            SuspendLayout();
            ToolbarIcons.ApplyWindowIcon(this);
            app=application;bridge=call;
            Text=PluginLanguage.Text("二级减速器 — 完整设计流程","Two-stage reducer — Design");Width=1180;Height=820;MinimumSize=new Size(950,650);
            StartPosition=FormStartPosition.CenterScreen;Font=new Font("Microsoft YaHei UI",10);BackColor=Color.White;
            var left=new Panel{Dock=DockStyle.Left,Width=190,Padding=new Padding(8,12,8,8),BackColor=Color.FromArgb(240,244,249)};
            for(int i=0;i<Titles.Length;i++)navigation.Items.Add((i+1)+".  "+Titles[i]);
            navigation.SelectedIndexChanged+=(s,e)=>SelectPage(navigation.SelectedIndex);left.Controls.Add(navigation);
            Controls.Add(content);Controls.Add(left);Controls.Add(footer);Controls.Add(status);Controls.Add(toolbar);Controls.Add(heading);
            DesignWizard.AddButton(toolbar,PluginLanguage.Text("打开项目","Open project"),OpenProject);DesignWizard.AddButton(toolbar,PluginLanguage.Text("保存项目","Save project"),SaveProject);
            toolbar.Controls.Add(autoButton);toolbar.Controls.Add(calculateButton);
            DesignWizard.AddButton(toolbar,PluginLanguage.Text("设计参考图表","Reference charts"),()=>DesignWizard.ShowReferences(this,Error));
            autoButton.Click+=(s,e)=>Compute(true);calculateButton.Click+=(s,e)=>Compute(false);
            DesignWizard.AddButton(footer,PluginLanguage.Text("下一步 →","Next →"),()=>navigation.SelectedIndex=Math.Min(7,navigation.SelectedIndex+1));
            DesignWizard.AddButton(footer,PluginLanguage.Text("← 上一步","← Back"),()=>navigation.SelectedIndex=Math.Max(0,navigation.SelectedIndex-1));
            for(int i=0;i<pages.Length;i++){pages[i]=new Panel{Dock=DockStyle.Fill,Padding=new Padding(14,7,14,12),Visible=false};content.Controls.Add(pages[i]);}
            BuildProject();BuildOperating();BuildRatios();BuildGear(3,"high",highSummary);BuildGear(4,"low",lowSummary);BuildShafts();BuildChecks();BuildGeneration();
            navigation.SelectedIndex=0;UpdateActions();status.Text=PluginLanguage.Text("填写工况、两级齿轮参数，点击“重新计算与校核”。","Enter operating conditions and gear parameters, then choose Recalculate and check.");
            Shown+=(s,e)=>{var area=Screen.FromControl(this).WorkingArea;
                MinimumSize=new Size(Math.Min(MinimumSize.Width,area.Width),Math.Min(MinimumSize.Height,area.Height));
                Width=Math.Min(Width,area.Width);Height=Math.Min(Height,area.Height);
                Location=new Point(area.Left+(area.Width-Width)/2,area.Top+(area.Height-Height)/2);
                navigation.SelectedIndex=0;SelectPage(0);
                RunBridge(new Dictionary<string,object>{{"action","two_schema"}},PluginLanguage.Text("正在载入设计参数…","Loading design parameters…"),response=>{
                    var defaults=Map(Get(Map(Get(response,"schema")),"defaults"));
                    applying=true;try{foreach(var item in defaults){Field field;if(fields.TryGetValue(item.Key,out field))SetFieldValue(field,item.Value);}}finally{applying=false;}
                    if(initialProject!=null)LoadProjectSnapshot(initialProject);
                    else status.Text=PluginLanguage.Text("参数已就绪；可按参考装配的默认尺寸计算，或修改两级齿轮参数。","Parameters are ready. Calculate with the reference dimensions or change either gear pair.");});};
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
        static TextBox ReadOnlyText(){return new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,BackColor=Color.White,Font=new Font("Microsoft YaHei UI",10)};}
        static DataGridView Grid(bool readOnly){return DesignWizard.Grid(readOnly);}
        static void Columns(DataGridView grid,params string[] titles){foreach(string title in titles)grid.Columns.Add(title,title);}
        static Label Note(string value,int height){return new Label{Dock=DockStyle.Top,Height=height,Padding=new Padding(4,5,4,3),Text=value,ForeColor=Color.FromArgb(65,75,88)};}
        DataGridView InputGrid(Control parent,string note){var grid=Grid(false);Columns(grid,PluginLanguage.Text("参数","Parameter"),PluginLanguage.Text("数值","Value"),PluginLanguage.Text("单位","Unit"),PluginLanguage.Text("说明","Description"));
            foreach(int index in new[]{0,2,3})grid.Columns[index].ReadOnly=true;
            grid.Columns[0].FillWeight=30;grid.Columns[1].FillWeight=20;grid.Columns[2].FillWeight=12;grid.Columns[3].FillWeight=45;
            grid.DefaultCellStyle.WrapMode=DataGridViewTriState.True;
            parent.Controls.Add(grid);if(!String.IsNullOrEmpty(note))parent.Controls.Add(Note(note,65));
            inputs.Add(grid);grid.CellValueChanged+=(s,e)=>{if(applying||e.RowIndex<0||e.ColumnIndex!=1)return;var material=grid[e.ColumnIndex,e.RowIndex] as MaterialChoiceCell;if(material==null||!material.HandleChoice(this))MarkDirty();};
            grid.CurrentCellDirtyStateChanged+=(s,e)=>{if(grid.IsCurrentCellDirty&&grid.CurrentCell is MaterialChoiceCell)grid.CommitEdit(DataGridViewDataErrorContexts.Commit);};
            grid.DataError+=(s,e)=>{e.ThrowException=false;status.Text=PluginLanguage.Text("请检查输入值。","Check the input value.");};return grid;}
        void Row(DataGridView grid,string key,string label,object value,string unit,string note){int row=grid.Rows.Add(label,value,unit,note);
            fields[key]=new Field{Cell=grid.Rows[row].Cells[1],Numeric=!(value is string)};}
        void GearTypeRow(DataGridView grid,string key){
            int row=grid.Rows.Add(PluginLanguage.Text("齿轮类型","Gear type"),null,"—","");
            var choice=new DesignChoiceCell{DisplayMember="Label",ValueMember="Id",DataSource=new[]{
                new GearTypeChoice{Id="spur",Label=PluginLanguage.Text("直齿","Spur")},
                new GearTypeChoice{Id="helical",Label=PluginLanguage.Text("斜齿","Helical")}}};choice.Value="spur";
            grid.Rows[row].Cells[1]=choice;fields[key]=new Field{Cell=choice,Numeric=false};
        }
        void BuildProject(){var table=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,Padding=new Padding(15)};
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,110));table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            Control[] values={projectName,designer,projectNumber,notes};string[] labels={PluginLanguage.Text("项目名称","Project name"),PluginLanguage.Text("设计者","Designer"),PluginLanguage.Text("项目编号","Project number"),PluginLanguage.Text("项目备注","Project notes")};
            for(int i=0;i<values.Length;i++){values[i].Dock=DockStyle.Fill;table.Controls.Add(new Label{Text=labels[i],AutoSize=true,Padding=new Padding(0,5,0,0)},0,i);table.Controls.Add(values[i],1,i);}
            pages[0].Controls.Add(table);pages[0].Controls.Add(Note(PluginLanguage.Text("本流程面向无 V 带的二级直齿或斜齿圆柱齿轮减速器。项目可保存后重新打开；载入后需重新计算。","This workflow covers two-stage spur or helical reducers without a V-belt. Recalculate after opening a saved project."),55));}
        void BuildOperating(){var g=InputGrid(pages[1],PluginLanguage.Text("直接填写减速器输入轴功率和转速；目标输出转速用于分配两级传动比。效率用于估算中间轴与输出轴功率。","Enter input shaft power and speed. Target output speed sets the ratio split. Efficiencies estimate intermediate and output shaft power."));
            Row(g,"input_power_kw",PluginLanguage.Text("减速器输入功率","Reducer input power"),1.1178,"kW",PluginLanguage.Text("输入轴实际功率","Actual input shaft power"));Row(g,"input_speed_rpm",PluginLanguage.Text("减速器输入转速","Reducer input speed"),1400.0,"r/min",PluginLanguage.Text("输入轴实际转速","Actual input shaft speed"));
            Row(g,"target_output_speed_rpm",PluginLanguage.Text("目标输出转速","Target output speed"),119.0,"r/min",PluginLanguage.Text("用于计算目标传动比","Used to calculate the target ratio"));
            Row(g,"bearing_efficiency",PluginLanguage.Text("每级轴承效率","Bearing efficiency per stage"),0.99,"—",PluginLanguage.Text("每级功率计算计入一次","Applied once per stage"));Row(g,"gear_efficiency",PluginLanguage.Text("每级齿轮效率","Gear efficiency per stage"),0.98,"—",PluginLanguage.Text("每级功率计算计入一次","Applied once per stage"));
            Row(g,"life_years",PluginLanguage.Text("工作年限","Design life"),8.0,PluginLanguage.Text("年","years"),"");Row(g,"days_per_year",PluginLanguage.Text("每年工作天数","Working days per year"),300.0,PluginLanguage.Text("天","days"),"");Row(g,"hours_per_day",PluginLanguage.Text("每日工作小时","Working hours per day"),8.0,"h","");
            Row(g,"application_factor",PluginLanguage.Text("使用系数 KA","Service factor KA"),1.0,"—",PluginLanguage.Text("按工况查取","Look up for the operating conditions"));}
        void BuildRatios(){var g=InputGrid(pages[2],PluginLanguage.Text("总传动比 i=输入转速/目标输出转速；推荐 i1≈√(i·λ)、i2≈i/i1。点击“自动分配齿数”仅调整两级大齿轮齿数；手动齿数按实际传动比校核。","Total ratio i = input speed / target output speed. Suggested split: i1 ≈ √(i·λ), i2 ≈ i/i1. Automatic allocation changes the two driven gear tooth counts. Manual counts are checked against the actual ratio."));
            Row(g,"ratio_distribution_factor",PluginLanguage.Text("高速/低速级分配系数 λ","High/low stage split factor λ"),1.31,"—",PluginLanguage.Text("自动分配齿数时使用","Used for automatic tooth allocation"));Row(g,"speed_tolerance",PluginLanguage.Text("输出转速允许偏差","Output speed tolerance"),0.05,PluginLanguage.Text("比例","Fraction"),PluginLanguage.Text("0.05 表示 5%","0.05 means 5%"));
            Row(g,"high_pinion_teeth",PluginLanguage.Text("高速级小齿轮齿数","High-stage pinion teeth"),29,PluginLanguage.Text("齿","teeth"),"");Row(g,"high_wheel_teeth",PluginLanguage.Text("高速级大齿轮齿数","High-stage gear teeth"),114,PluginLanguage.Text("齿","teeth"),"");
            Row(g,"low_pinion_teeth",PluginLanguage.Text("低速级小齿轮齿数","Low-stage pinion teeth"),38,PluginLanguage.Text("齿","teeth"),"");Row(g,"low_wheel_teeth",PluginLanguage.Text("低速级大齿轮齿数","Low-stage gear teeth"),114,PluginLanguage.Text("齿","teeth"),"");}
        // Keep each K and its full index together on the coefficient line.
        sealed class GearNote : Label {
            readonly string intro=PluginLanguage.Text(
                "高速级和低速级分别进行齿面接触强度与齿根弯曲强度初算。许用应力需计入寿命和安全修正。",
                "Check tooth contact and root bending strength separately for each stage. Include life and safety factors in allowable stresses.");
            readonly string prefix=PluginLanguage.Text("请查图表后填写 ","Use the charts to enter ");
            static readonly string[] indices={"v","Hα","Fα","Hβ","Fβ"};
            public GearNote() {
                Dock=DockStyle.Top;Height=65;Padding=new Padding(4,5,4,3);
                ForeColor=Color.FromArgb(65,75,88);
                Text=intro+"\n"+prefix+String.Join(PluginLanguage.Text("、",", "),indices.Select(i=>"K"+i))+PluginLanguage.Text("。",".");
                SetStyle(ControlStyles.ResizeRedraw,true);
                FitText();
            }
            const TextFormatFlags flags=TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding;
            int introHeight;
            protected override void OnResize(EventArgs e) {base.OnResize(e);FitText();}
            protected override void OnFontChanged(EventArgs e) {base.OnFontChanged(e);FitText();}
            void FitText() {
                int width=ClientSize.Width-Padding.Horizontal;
                if(width<=0||String.IsNullOrEmpty(intro))return;
                introHeight=TextRenderer.MeasureText(intro,Font,new Size(width,Int32.MaxValue),flags|TextFormatFlags.WordBreak).Height;
                int needed=Padding.Vertical+introHeight+Font.Height*3/2;
                if(Height!=needed)Height=needed;
            }
            protected override void OnPaint(PaintEventArgs e) {
                var bounds=new Rectangle(Padding.Left,Padding.Top,ClientSize.Width-Padding.Horizontal,introHeight);
                TextRenderer.DrawText(e.Graphics,intro,Font,bounds,ForeColor,flags|TextFormatFlags.WordBreak);
                int x=bounds.Left,y=bounds.Bottom+Math.Max(1,Font.Height/6);
                using(var small=new Font(Font.FontFamily,Font.Size*.75f,Font.Style,Font.Unit)) {
                    Action<string,Font,int> draw=(text,font,drop)=>{
                        TextRenderer.DrawText(e.Graphics,text,font,new Point(x,y+drop),ForeColor,flags);
                        x+=TextRenderer.MeasureText(e.Graphics,text,font,Size.Empty,flags).Width;
                    };
                    draw(prefix,Font,0);
                    for(int i=0;i<indices.Length;i++) {
                        if(i!=0)draw(PluginLanguage.Text("、",i==indices.Length-1?", and ":", "),Font,0);
                        draw("K",Font,0);
                        draw(indices[i],small,Font.Height-small.Height+Math.Max(1,Font.Height/8));
                    }
                    draw(PluginLanguage.Text("。","."),Font,0);
                }
            }
        }
        void BuildGear(int pageIndex,string prefix,TextBox summary){var tabs=new TabControl{Dock=DockStyle.Fill};var parameters=new TabPage(PluginLanguage.Text("材料、几何与载荷系数","Materials, geometry, and load factors"));var computed=new TabPage(PluginLanguage.Text("当前校核结果","Current check results"));
            tabs.TabPages.Add(parameters);tabs.TabPages.Add(computed);pages[pageIndex].Controls.Add(tabs);
            var g=InputGrid(parameters,"");parameters.Controls.Add(new GearNote());computed.Controls.Add(summary);
            bool high=prefix=="high";
            GearTypeRow(g,prefix+"_gear_type");
            Row(g,prefix+"_helix_angle",PluginLanguage.Text("小齿轮螺旋角","Pinion helix angle"),0.0,"°",PluginLanguage.Text("正负号表示旋向；配对大齿轮自动取反，直齿填 0","The sign sets helix hand. The mating wheel has the opposite hand. Enter 0 for spur gears."));
            Row(g,prefix+"_module",PluginLanguage.Text("法面标准模数","Standard normal module"),high?1.25:1.5,"mm",PluginLanguage.Text("从标准模数系列中取值","Choose from the standard module series"));
            Row(g,prefix+"_pinion_width",PluginLanguage.Text("小齿轮齿宽","Pinion face width"),high?40.0:62.0,"mm",PluginLanguage.Text("进入原生模型","Used in the native model"));Row(g,prefix+"_wheel_width",PluginLanguage.Text("大齿轮齿宽","Gear face width"),high?36.25:57.0,"mm",PluginLanguage.Text("进入原生模型","Used in the native model"));
            MaterialRow(g,prefix+"_gear_material",PluginLanguage.Text("齿轮副材料","Gear pair material"),MaterialCatalog.Gear);
            Row(g,prefix+"_contact_allow",PluginLanguage.Text("许用接触应力","Allowable contact stress"),600.0,"MPa",PluginLanguage.Text("人工确认材料依据","Confirm the material basis"));Row(g,prefix+"_bend_allow",PluginLanguage.Text("许用弯曲应力","Allowable bending stress"),180.0,"MPa",PluginLanguage.Text("两齿轮当前采用同一许用值","Both gears use the same allowable value here"));
            Row(g,prefix+"_kv",PluginLanguage.Text("动载系数 Kv","Dynamic factor Kv"),1.2,"—",PluginLanguage.Text("教材动载系数图","Dynamic factor reference chart"));Row(g,prefix+"_kha",PluginLanguage.Text("接触齿间系数 KHα","Contact transverse factor KHα"),1.0,"—",PluginLanguage.Text("参考齿间载荷表","Transverse load table"));
            Row(g,prefix+"_kfa",PluginLanguage.Text("弯曲齿间系数 KFα","Bending transverse factor KFα"),1.0,"—",PluginLanguage.Text("参考齿间载荷表","Transverse load table"));Row(g,prefix+"_khb",PluginLanguage.Text("接触齿向系数 KHβ","Contact face-load factor KHβ"),1.0,"—",PluginLanguage.Text("参考齿向载荷表","Face-load distribution table"));
            Row(g,prefix+"_kfb",PluginLanguage.Text("弯曲齿向系数 KFβ","Bending face-load factor KFβ"),1.0,"—",PluginLanguage.Text("参考齿向载荷图","Face-load distribution chart"));}
        void BuildShafts(){Columns(shaftResults,PluginLanguage.Text("轴","Shaft"),PluginLanguage.Text("功率 / kW","Power / kW"),PluginLanguage.Text("转速 / r/min","Speed / r/min"),PluginLanguage.Text("转矩 / N·mm","Torque / N·mm"),PluginLanguage.Text("轴承","Bearing"),"L10h / h",PluginLanguage.Text("危险截面 / MPa","Critical-section stress / MPa"));
            pages[5].Controls.Add(shaftResults);pages[5].Controls.Add(Note(PluginLanguage.Text("三轴以参考装配的轴颈、轴承和键为初始结构。按两级齿轮力、简支梁和最不利同向载荷初算中间轴；输入/输出联轴器初选、润滑建议见计算过程。","Initial journals, bearings, and keys follow the reference assembly. The intermediate shaft uses both mesh forces, simple supports, and the worst same-direction load. See the calculation details for coupling selection and lubrication."),72));
            var table=InputGrid(pages[5],""); // allowable values above the read-only results
            table.Dock=DockStyle.Top;table.Height=180;
            MaterialRow(table,"shaft_material",PluginLanguage.Text("三轴材料","Shaft material"),MaterialCatalog.Shaft);
            Row(table,"shaft_allow_mpa",PluginLanguage.Text("轴许用弯扭应力","Allowable combined shaft stress"),60.0,"MPa",PluginLanguage.Text("人工确认材料与安全系数","Confirm material and safety factor"));
            MaterialRow(table,"key_material",PluginLanguage.Text("平键材料","Key material"),MaterialCatalog.Key);
            Row(table,"key_allow_mpa",PluginLanguage.Text("键许用挤压应力","Allowable key bearing pressure"),100.0,"MPa",PluginLanguage.Text("人工确认键材与轮毂材料","Confirm key and hub materials"));

        }
        void MaterialRow(DataGridView grid,string key,string label,string use) {
            int row=grid.Rows.Add(label,null,"—",PluginLanguage.Text("可选预设材料或自定义，空白沿用默认材料。","Choose a preset or enter a custom material. Leave blank to use the default."));
            var cell=new MaterialChoiceCell(use,new[]{""},"");
            grid.Rows[row].Cells[1]=cell;
            fields[key]=new Field{Cell=cell,Numeric=false};
        }
        static void SetFieldValue(Field field,object value) {
            var material=field.Cell as MaterialChoiceCell;
            if(material!=null)material.SetValue(value);else field.Cell.Value=value;
        }
        void BuildChecks(){Columns(checks,PluginLanguage.Text("校核项目","Check"),PluginLanguage.Text("计算值","Calculated value"),PluginLanguage.Text("许用/目标","Allowable / target"),PluginLanguage.Text("结论","Status"));
            var tabs=new TabControl{Dock=DockStyle.Fill};var checksPage=new TabPage(PluginLanguage.Text("逐项校核","Individual checks"));var processPage=new TabPage(PluginLanguage.Text("计算过程与依据","Calculations and references"));
            checksPage.Controls.Add(checks);processPage.Controls.Add(steps);tabs.TabPages.Add(checksPage);tabs.TabPages.Add(processPage);pages[6].Controls.Add(tabs);
            pages[6].Controls.Add(Note(PluginLanguage.Text("任一齿轮、三轴、轴承、键、转速或原生装配几何校核未通过时，不能导出或生成模型。计算为初步设计，制造前还需完整工程复核。","Export and modeling require passing checks for both gear pairs, shafts, bearings, keys, speed, and native geometry. Complete the engineering review before manufacturing."),62));}
        void BuildGeneration(){var actions=new FlowLayoutPanel{Dock=DockStyle.Top,Height=94,WrapContents=true,Padding=new Padding(0,10,0,0)};
            foreach(var button in new[]{exportButton,generateButton,reportButton,openOutput,openReport})actions.Controls.Add(button);
            pages[7].Controls.Add(generationSummary);pages[7].Controls.Add(Note(PluginLanguage.Text("保存建模方案将写出 schema v5 参数；生成模型会使用已校核的齿数、模数、齿宽和轴线尺寸。更改高级尺寸后必须重新校核。","The modeling plan saves schema v5 parameters. Models use the checked tooth counts, modules, face widths, and shaft layout. Recalculate after advanced edits."),65));pages[7].Controls.Add(addMates);pages[7].Controls.Add(actions);
            exportButton.Click+=(s,e)=>Prepare(false);generateButton.Click+=(s,e)=>Prepare(true);reportButton.Click+=(s,e)=>Report();
            openOutput.Click+=(s,e)=>OpenPath(outputFolder);openReport.Click+=(s,e)=>OpenPath(reportFile);}
        void SelectPage(int index){if(index<0)return;for(int i=0;i<pages.Length;i++)pages[i].Visible=i==index;heading.Text=(index+1)+" / 8  "+Titles[index];pages[index].BringToFront();}
        void MarkDirty(){dirty=true;design=null;modelFile=null;outputFolder=null;reportFile=null;shaftResults.Rows.Clear();checks.Rows.Clear();steps.Clear();highSummary.Clear();lowSummary.Clear();
            generationSummary.Text=PluginLanguage.Text("设计参数已修改，请重新计算与校核。","Design parameters changed. Recalculate and check.");status.Text=PluginLanguage.Text("参数已修改，旧结果已失效。","Parameters changed. Previous results are out of date.");UpdateActions();}
        void UpdateActions(){bool ready=!dirty&&design!=null&&Flag(design,"system_checks_passed")&&!busy;
            autoButton.Enabled=calculateButton.Enabled=!busy;exportButton.Enabled=generateButton.Enabled=reportButton.Enabled=ready;
            openOutput.Enabled=!busy&&Directory.Exists(outputFolder);openReport.Enabled=!busy&&File.Exists(reportFile);}
        void SetBusy(bool value,string message){busy=value;navigation.Enabled=content.Enabled=toolbar.Enabled=footer.Enabled=!value;status.Text=message;status.Update();UpdateActions();}
        static Dictionary<string,object> Map(object value){return value as Dictionary<string,object>??new Dictionary<string,object>();}
        static object Get(Dictionary<string,object> value,string key){object found;return value!=null&&value.TryGetValue(key,out found)?found:null;}
        static bool Flag(Dictionary<string,object> value,string key){return Object.Equals(Get(value,key),true);}
        static string Display(object value){if(value==null)return "—";if(value is double||value is float||value is decimal)return Convert.ToDouble(value).ToString("0.###",CultureInfo.CurrentCulture);
            if(value is IList)return String.Join(" ~ ",((IList)value).Cast<object>().Select(Display).ToArray());
            return Convert.ToString(value,CultureInfo.CurrentCulture);}
        Dictionary<string,object> Collect(){foreach(var grid in inputs)grid.EndEdit();var result=new Dictionary<string,object>();
            foreach(var item in fields){var value=item.Value.Cell.Value;if(!item.Value.Numeric){result[item.Key]=Convert.ToString(value).Trim();continue;}
                double number;string raw=Convert.ToString(value,CultureInfo.CurrentCulture);
                if(!Double.TryParse(raw,NumberStyles.Float,CultureInfo.CurrentCulture,out number)&&!Double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out number))throw new ArgumentException(item.Key+PluginLanguage.Text(" 请输入数值。"," requires a number."));
                result[item.Key]=number;}return result;}
        Dictionary<string,object> Project(){if(String.IsNullOrWhiteSpace(projectName.Text))throw new ArgumentException(PluginLanguage.Text("项目名称不能为空。","Project name is required."));
            return new Dictionary<string,object>{{"name",projectName.Text.Trim()},{"designer",designer.Text.Trim()},{"number",projectNumber.Text.Trim()},{"notes",notes.Text},{"date",DateTime.Now.ToString("yyyy-MM-dd")}};}
        string WorkFolder(){if(workFolder==null){workFolder=Path.Combine(Generator.ProjectRoot(),"design_projects",DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")+"_two_"+Guid.NewGuid().ToString("N").Substring(0,6));}return workFolder;}
        Dictionary<string,object> Request(string action){return RequestForOutput(action,null);}
        Dictionary<string,object> RequestForOutput(string action,string outputDirectory){return new Dictionary<string,object>{{"action",action},{"project",Project()},{"parameters",Collect()},{"output_dir",outputDirectory??WorkFolder()}};}
        void RunBridge(Dictionary<string,object> request,string message,Action<Dictionary<string,object>> completed){if(busy)return;SetBusy(true,message);
            var worker=new BackgroundWorker();worker.DoWork+=(s,e)=>e.Result=bridge(request);worker.RunWorkerCompleted+=(s,e)=>{SetBusy(false,PluginLanguage.Text("操作完成。","Done."));
                try{if(e.Error!=null)throw e.Error;var response=(Dictionary<string,object>)e.Result;if(!Flag(response,"ok"))throw new ArgumentException(Display(Get(response,"error")));completed(response);}
                catch(Exception error){Error(error);}finally{worker.Dispose();UpdateActions();}};worker.RunWorkerAsync();}
        void Compute(bool automatic){try{RunBridge(Request(automatic?"two_auto":"two_calculate"),automatic?PluginLanguage.Text("正在分配两级齿数…","Allocating tooth counts…"):PluginLanguage.Text("正在计算两级齿轮、三轴和装配…","Calculating both gear pairs, three shafts, and the assembly…"),response=>{
            ApplyDesign(Map(Get(response,"design")));
            if(automatic)navigation.SelectedIndex=2;
            status.Text=Flag(design,"system_checks_passed")?PluginLanguage.Text("结果已更新，初步系统校核通过。","Results updated. Preliminary system checks passed."):PluginLanguage.Text("结果已更新，请在第 7 步“计算与校核”查看未通过项。","Results updated. See Calculations and checks for failed checks.");});}catch(Exception error){Error(error);}}
        void ApplyDesign(Dictionary<string,object> value,bool keepArtifacts=false){if(value.Count==0)throw new ArgumentException(PluginLanguage.Text("计算结果为空。","No calculation results were returned."));applying=true;try{
                design=value;foreach(var item in Map(Get(value,"inputs"))){Field field;if(fields.TryGetValue(item.Key,out field))SetFieldValue(field,item.Value);}
                dirty=false;if(!keepArtifacts){modelFile=null;outputFolder=null;reportFile=null;}Render();RenderArtifacts();}finally{applying=false;}UpdateActions();}
        void RenderArtifacts(){if(File.Exists(modelFile))generationSummary.AppendText(System.Environment.NewLine+PluginLanguage.Text("建模参数：","Modeling parameters:")+modelFile);
            if(Directory.Exists(outputFolder))generationSummary.AppendText(System.Environment.NewLine+PluginLanguage.Text("已生成模型：","Generated model:")+outputFolder);
            if(File.Exists(reportFile))generationSummary.AppendText(System.Environment.NewLine+PluginLanguage.Text("设计说明书：","Design report:")+reportFile);}
        void Render(){var ratio=Map(Get(design,"ratio"));var values=Map(Get(design,"inputs"));
            foreach(var pair in new[]{new{Stage="high_stage",Label=PluginLanguage.Text("高速级","High stage"),Box=highSummary},new{Stage="low_stage",Label=PluginLanguage.Text("低速级","Low stage"),Box=lowSummary}}){
                var stage=Map(Get(design,pair.Stage));var results=Map(Get(stage,"results"));var text=new System.Text.StringBuilder();
                string prefix=pair.Stage=="high_stage"?"high":"low";
                text.AppendLine(pair.Label+(Convert.ToString(Get(Map(Get(design,"inputs")),prefix+"_gear_type"))=="helical"?PluginLanguage.Text("斜齿副"," helical pair"):PluginLanguage.Text("直齿副"," spur pair")))
                    .AppendLine(PluginLanguage.Text("小齿轮螺旋角：","Pinion helix angle:")+Display(Get(Map(Get(design,"inputs")),prefix+"_helix_angle"))+"°")
                    .AppendLine(PluginLanguage.Text("分度圆：","Pitch diameters:")+Display(Get(results,"dPinion"))+" / "+Display(Get(results,"dGear"))+" mm")
                    .AppendLine(PluginLanguage.Text("中心距：","Center distance:")+Display(Get(results,"centerDistance"))+" mm")
                    .AppendLine(PluginLanguage.Text("切向载荷：","Tangential load:")+Display(Get(results,"tangentialForce"))+" N")
                    .AppendLine(PluginLanguage.Text("齿面接触应力：","Tooth contact stress:")+Display(Get(results,"contactStress"))+" MPa")
                    .AppendLine(PluginLanguage.Text("小齿轮弯曲应力：","Pinion bending stress:")+Display(Get(results,"pinionBendStress"))+" MPa")
                    .AppendLine(PluginLanguage.Text("大齿轮弯曲应力：","Gear bending stress:")+Display(Get(results,"gearBendStress"))+" MPa")
                    .AppendLine(PluginLanguage.Text("节线速度：","Pitch-line speed:")+Display(Get(results,"pitchLineVelocity"))+" m/s")
                    .AppendLine(PluginLanguage.Text("初步齿轮校核：","Preliminary gear checks:")+(Flag(stage,"gear_checks_passed")?PluginLanguage.Text("满足","Pass"):PluginLanguage.Text("需调整","Review")));pair.Box.Text=text.ToString();}
            shaftResults.Rows.Clear();foreach(var item in Map(Get(design,"shafts"))){var shaft=Map(item.Value);
                shaftResults.Rows.Add(ShaftLabel(item.Key),Display(Get(shaft,"power_kw")),Display(Get(shaft,"speed_rpm")),Display(Get(shaft,"torque_nmm")),
                    Display(Get(shaft,"bearing")),Display(Get(shaft,"bearing_life_h")),Display(Get(shaft,"shaft_stress_mpa")));}
            var failedChecks=new List<string>();
            checks.Rows.Clear();foreach(var item in Map(Get(design,"checks"))){var check=Map(item.Value);object limit=Get(check,"limit")??Get(check,"minimum")??Get(check,"limits");
                bool passed=Flag(check,"passed");
                string value=Display(Get(check,"value")),target=Display(limit);
                if(PluginLanguage.English&&item.Key=="native_geometry") {
                    value=passed?"Geometry verified":"Geometry needs review";
                    target="Schema v5 assembly layout";
                }
                if(!passed)failedChecks.Add(CheckLabel(item.Key));
                int row=checks.Rows.Add(CheckLabel(item.Key),value,target,passed?PluginLanguage.Text("满足","Pass"):PluginLanguage.Text("需调整","Review"));
                checks.Rows[row].Cells[3].Style.ForeColor=Flag(check,"passed")?Color.DarkGreen:Color.Firebrick;}
            var process=new System.Text.StringBuilder();
            if(PluginLanguage.English) {
                process.AppendLine("Transmission ratio and efficiency")
                    .AppendLine("i = i1 × i2 = "+Display(Get(ratio,"high"))+" × "+Display(Get(ratio,"low"))+" = "+Display(Get(ratio,"actual")))
                    .AppendLine("η = (ηg × ηb)² = "+Display(Get(design,"efficiency"))).AppendLine()
                    .AppendLine(highSummary.Text).AppendLine().AppendLine(lowSummary.Text).AppendLine()
                    .AppendLine("Shaft and bearing results are on the Shafts and bearings page.")
                    .AppendLine("Verify the material allowables, load factors, and assembly geometry for the operating conditions.");
            } else {
                foreach(object item in Items(Get(design,"calculation_steps"))){var step=Map(item);
                    process.AppendLine(Display(Get(step,"title"))).AppendLine(Display(Get(step,"text"))).AppendLine();}
                process.AppendLine("适用范围与复核项");
                foreach(object item in Items(Get(design,"limitations")))process.AppendLine("• "+Display(item));
            }
            if(failedChecks.Count>0)
                process.Insert(0,PluginLanguage.Text("未通过的校核项","Failed checks")+" ("+failedChecks.Count+") "+
                    String.Join(PluginLanguage.Text("、",", "),failedChecks)+System.Environment.NewLine+
                    PluginLanguage.Text("请按下表核对计算值与要求值。轴承、轴径和键规格沿用参考设计，调整齿轮后仍需单独校核。",
                        "Compare actual and required values. Bearings, journals and keys retain their reference sizes and need separate checks.")+System.Environment.NewLine);
            steps.Text=process.ToString();
            generationSummary.Text=PluginLanguage.Text("减速器输入功率/转速：","Reducer input power and speed:")+Display(Get(values,"input_power_kw"))+" kW / "+Display(Get(values,"input_speed_rpm"))+" r/min。"+System.Environment.NewLine+
                PluginLanguage.Text("高速级/低速级实际传动比：","Actual high- and low-stage ratios:")+Display(Get(ratio,"high"))+" / "+Display(Get(ratio,"low"))+PluginLanguage.Text("；输出转速 ",", output speed ")+Display(Get(ratio,"output_speed_rpm"))+" r/min。"+System.Environment.NewLine+
                PluginLanguage.Text("校核状态：","Check status:")+(Flag(design,"system_checks_passed")?PluginLanguage.Text("初步通过，可导出","Preliminary checks passed. Export is available."):PluginLanguage.Text("有未通过项，请查看第 7 步","Some checks failed. See Calculations and checks.")+" "+String.Join(PluginLanguage.Text("、",", "),failedChecks.ToArray()))+System.Environment.NewLine+
                PluginLanguage.Text("模型基于参考件的三轴、轴承和箱体结构；改变轴颈、轴承或键规格需重新校核。","The model follows the reference shafts, bearings, and housing. Recheck after changing journals, bearings, or keys.");}
        static IEnumerable Items(object value){return value as IEnumerable??new object[0];}
        static string ShaftLabel(string key){switch(key){case "input":return PluginLanguage.Text("高速轴","High-speed shaft");case "intermediate":return PluginLanguage.Text("中间轴","Intermediate shaft");case "output":return PluginLanguage.Text("低速轴","Low-speed shaft");default:return key;}}
        static string CheckLabel(string key){if(key=="output_speed")return PluginLanguage.Text("输出转速偏差","Output speed deviation");if(key=="native_geometry")return PluginLanguage.Text("原生装配几何","Native assembly geometry");
            string[] parts=key.Split('_');string prefix=parts.Length>0?parts[0]:"";string label=prefix=="high"?PluginLanguage.Text("高速级","High stage"):prefix=="low"?PluginLanguage.Text("低速级","Low stage"):ShaftLabel(prefix);
            if(key.EndsWith("contact_strength"))return label+PluginLanguage.Text("接触强度","Contact strength");if(key.EndsWith("pinion_bending"))return label+PluginLanguage.Text("小齿轮弯曲","Pinion bending strength");if(key.EndsWith("gear_bending"))return label+PluginLanguage.Text("大齿轮弯曲","Gear bending strength");
            if(key.EndsWith("bearing_life"))return label+PluginLanguage.Text("轴承寿命","Bearing life");if(key.EndsWith("bearing_speed"))return label+PluginLanguage.Text("轴承限速","Bearing speed limit");
            if(key.EndsWith("shaft_stress"))return label+PluginLanguage.Text("轴弯扭应力","Combined shaft stress");if(key.EndsWith("shaft_diameter"))return label+PluginLanguage.Text("轴径初算","Preliminary shaft diameter");
            if(key.EndsWith("coupling"))return label+PluginLanguage.Text("联轴器初选","Preliminary coupling selection");
            if(key.EndsWith("bearing_geometry"))return label+PluginLanguage.Text("轴承跨距","Bearing span");if(key.EndsWith("bearing_catalog"))return label+PluginLanguage.Text("轴承型号","Bearing model");
            if(key.Contains("_key_"))return label+PluginLanguage.Text("键压强 ","Key bearing pressure ")+parts[parts.Length-1];
            if(key.EndsWith("center_distance"))return label+PluginLanguage.Text("中心距","Center distance");if(key.EndsWith("design_module"))return label+PluginLanguage.Text("模数","Module");
            if(key.EndsWith("coefficient_domain"))return label+PluginLanguage.Text("公式适用范围","Formula applicability");return key;}
        void RequireCurrent(){foreach(var grid in inputs)grid.EndEdit();if(dirty||design==null)throw new InvalidOperationException(PluginLanguage.Text("参数已更改或尚未计算，请先重新计算与校核。","Recalculate and check the design first."));
            if(!Flag(design,"system_checks_passed"))throw new InvalidOperationException(PluginLanguage.Text("当前存在未通过的校核，请查看第 7 步。","Resolve failed checks before continuing."));}
        void Prepare(bool generate){if(busy)return;try{RequireCurrent();
            string modelRoot=null;
            if(generate) {
                if(app==null)throw new InvalidOperationException(PluginLanguage.Text("请打开 SolidWorks 2024 后重新进入二级设计窗口生成原生模型。","Open SOLIDWORKS 2024 and reopen the two-stage design window."));
                modelRoot=Generator.ChooseOutputDirectory(this,PluginLanguage.Text("选择模型保存目录。零件和总装会保存在新的子文件夹中。","Choose where to save the model. Parts and assembly will be saved in a new subfolder."),Path.Combine(Generator.ProjectRoot(),"output"));
                if(modelRoot==null)return;
            }
            RunBridge(Request("two_export"),PluginLanguage.Text("正在保存已校核的二级建模方案…","Saving checked two-stage parameters…"),response=>{
            ApplyDesign(Map(Get(response,"design")),true);modelFile=Convert.ToString(Get(response,"model_parameters_file"));
            if(String.IsNullOrWhiteSpace(modelFile)||!File.Exists(modelFile))throw new FileNotFoundException(PluginLanguage.Text("模型参数未保存。","Model parameters were not saved."));
            Generator.Validate(json.Deserialize<Parameters>(File.ReadAllText(modelFile)));
            Render();RenderArtifacts();navigation.SelectedIndex=7;
            if(generate)GenerateNative(modelRoot);else status.Text=PluginLanguage.Text("二级建模方案已保存。","Two-stage modeling plan saved.");});}catch(Exception error){Error(error);}}
        bool closeAfterGeneration;
        void GenerateNative(string modelRoot){
            RequireCurrent();SetBusy(true,PluginLanguage.Text("正在生成三轴、两级齿轮和原生总装…","Generating the shafts, both gear stages, and the native assembly…"));try{
                outputFolder=Generator.Generate(app,modelFile,modelRoot,addMates.Checked);
                Render();RenderArtifacts();status.Text=addMates.Checked?PluginLanguage.Text("二级减速器零件与配合总装已生成。","Two-stage parts and mated assembly created."):PluginLanguage.Text("二级总装已生成，零件按计算位置固定。","Two-stage assembly created with components fixed at their calculated positions.");
            }catch(OperationCanceledException ex) {
                status.Text=ex.Message;
            }finally {
                SetBusy(false,status.Text);
                if(closeAfterGeneration) {closeAfterGeneration=false;BeginInvoke((Action)Close);}
            }}
        void Report(){if(busy)return;try{RequireCurrent();
            string root=Generator.ChooseOutputDirectory(this,PluginLanguage.Text("选择说明书保存目录。说明书会保存在新的子文件夹中。","Choose where to save the design report."),Path.Combine(Generator.ProjectRoot(),"design_projects"));
            if(root==null)return;
            RunBridge(RequestForOutput("two_report",Generator.ReportOutputDirectory(root)),PluginLanguage.Text("正在生成二级设计说明书…","Generating the two-stage design report…"),response=>{
            ApplyDesign(Map(Get(response,"design")),true);modelFile=Convert.ToString(Get(response,"model_parameters_file"));reportFile=Convert.ToString(Get(response,"report_file"));
            if(!File.Exists(reportFile))throw new FileNotFoundException(PluginLanguage.Text("未找到设计说明书。","Could not find the design report."));
            Render();RenderArtifacts();status.Text=PluginLanguage.Text("说明书已生成。","Design report created.");});}catch(Exception error){Error(error);}}
        void SaveProject(){try{var snapshot=new Dictionary<string,object>{{"format","two_stage_reducer_design_project"},{"version",1},{"project",Project()},{"parameters",Collect()}};
            using(var dialog=new SaveFileDialog{Title=PluginLanguage.Text("保存二级减速器设计项目","Save two-stage reducer project"),Filter=PluginLanguage.Text("设计项目 (*.json)|*.json","Design projects (*.json)|*.json"),FileName=PluginLanguage.Text("二级减速器设计项目.json","Two_stage_reducer_project.json")})
                if(dialog.ShowDialog(this)==DialogResult.OK){File.WriteAllText(dialog.FileName,json.Serialize(snapshot));status.Text=PluginLanguage.Text("项目已保存。","Project saved.");}}
            catch(Exception error){Error(error);}}
        void OpenProject(){try{using(var dialog=new OpenFileDialog{Title=PluginLanguage.Text("打开二级减速器设计项目","Open two-stage reducer project"),Filter=PluginLanguage.Text("设计项目 (*.json)|*.json","Design projects (*.json)|*.json")})if(dialog.ShowDialog(this)==DialogResult.OK)
            LoadProjectSnapshot(json.Deserialize<Dictionary<string,object>>(File.ReadAllText(dialog.FileName)));}
            catch(Exception error){Error(error);}}
        void LoadProjectSnapshot(Dictionary<string,object> snapshot){
            if(Convert.ToString(Get(snapshot,"format"))!="two_stage_reducer_design_project")throw new ArgumentException(PluginLanguage.Text("该文件不是二级减速器设计项目。","This is not a two-stage reducer project."));
            var values=Map(Get(snapshot,"parameters"));if(values.Count==0)values=Map(Get(Map(Get(snapshot,"design")),"inputs"));
            if(values.Count==0)throw new ArgumentException(PluginLanguage.Text("该文件没有可读取的设计方案。","This file does not contain a readable design."));
            if(!values.ContainsKey("input_power_kw")&&values.ContainsKey("working_power_kw")){
                double bearing=Convert.ToDouble(Get(values,"bearing_efficiency")??0.99),gear=Convert.ToDouble(Get(values,"gear_efficiency")??0.98),machine=Convert.ToDouble(Get(values,"machine_efficiency")??0.96);
                if(bearing<=0||gear<=0||machine<=0)throw new ArgumentException(PluginLanguage.Text("旧项目效率无效，无法换算输入功率。","The legacy efficiency is invalid, so input power cannot be converted."));
                values["input_power_kw"]=Convert.ToDouble(Get(values,"working_power_kw"))/(Math.Pow(bearing,3)*Math.Pow(gear,2)*machine);}
            if(!values.ContainsKey("input_speed_rpm")&&values.ContainsKey("motor_speed_rpm"))values["input_speed_rpm"]=values["motor_speed_rpm"];
            var project=Map(Get(snapshot,"project"));applying=true;try{
                projectName.Text=Convert.ToString(Get(project,"name"));designer.Text=Convert.ToString(Get(project,"designer"));
                projectNumber.Text=Convert.ToString(Get(project,"number"));notes.Text=Convert.ToString(Get(project,"notes"));
                foreach(string key in new[]{"high_gear_material","low_gear_material","shaft_material","key_material"})
                    SetFieldValue(fields[key],Get(values,key));
                foreach(var item in values){Field field;if(fields.TryGetValue(item.Key,out field))SetFieldValue(field,item.Value);}}
            finally{applying=false;}workFolder=null;MarkDirty();navigation.SelectedIndex=1;status.Text=PluginLanguage.Text("项目已载入；请重新计算与校核。","Project loaded. Recalculate and check.");}
        void OpenPath(string path){try{if(String.IsNullOrEmpty(path)||(!File.Exists(path)&&!Directory.Exists(path)))throw new FileNotFoundException(PluginLanguage.Text("结果尚未生成。","No output has been generated yet."));
            Process.Start(new ProcessStartInfo(path){UseShellExecute=true});}catch(Exception error){Error(error);}}
        void Error(Exception error){status.Text=PluginLanguage.Text("操作未完成：","Operation incomplete: ")+PluginLanguage.ErrorText(error.Message);MessageBox.Show(this,PluginLanguage.ErrorText(error.Message),PluginLanguage.Text("二级减速器设计","Two-stage Reducer Design"),MessageBoxButtons.OK,MessageBoxIcon.Information);}
    }
}
