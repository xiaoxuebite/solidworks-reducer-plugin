using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swpublished;
using SolidWorks.Interop.swconst;

[assembly: ComVisible(false)]

namespace ReducerSW {
    [ComVisible(true), Guid("6B5C4699-06DB-4A1C-A17F-C267532598D5"), ProgId("ReducerSW.Addin"), ClassInterface(ClassInterfaceType.AutoDispatch)]
    public class ReducerAddin : ISwAddin {
        SldWorks app;
        ICommandManager manager;
        CommandGroup commandGroup;
        Process designWindow;
        public bool ConnectToSW(object ThisSW, int cookie) {
            File.AppendAllText(Path.Combine(Generator.ProjectRoot(),"plugin-load.log"),DateTime.Now+" ConnectToSW "+BuildLocation()+System.Environment.NewLine);
            app = (SldWorks)ThisSW;
            app.SetAddinCallbackInfo2(0, this, cookie);
            manager = app.GetCommandManager(cookie);
            PluginLanguage.Reload();
            RefreshCommands();
            return true;
        }
        public void RefreshCommands() {
            string title=Ui("减速器生成器","Reducer Generator");
            foreach(int type in new[]{1,2,3})RemoveReducerTabs(type);
            manager.RemoveCommandGroup(240126);
            manager.RemoveCommandGroup(240127);
            manager.RemoveCommandGroup(240128);
            int error=0;
            commandGroup=manager.CreateCommandGroup2(240128,title,PluginLanguage.Text("一级与二级减速器设计和建模","Design and model one- and two-stage reducers"),title,-1,true,ref error);
            if(commandGroup==null || error!=(int)swCreateCommandGroupErrors.swCreateCommandGroup_Success) throw new Exception("CreateCommandGroup2 failed: "+error);
            string[] icons,mainIcons;
            ToolbarIcons.Write(Path.Combine(Path.GetDirectoryName(BuildLocation()),"icons"),out icons,out mainIcons);
            commandGroup.IconList=icons; commandGroup.MainIconList=mainIcons;
            int design=commandGroup.AddCommandItem2(Ui("一级减速器设计","One-stage design"),-1,PluginLanguage.Text("从工况、齿轮、轴系设计到校核、说明书和总装","Design gears and shafts, check results, and generate models and reports"),Ui("一级减速器设计","One-stage design"),(int)ToolbarIcons.Command.OneStageDesign,"Design","",1,3);
            int editor=commandGroup.AddCommandItem2(Ui("一级减速器建模","One-stage model"),-1,PluginLanguage.Text("编辑一级减速器参数并生成零件和总装","Edit one-stage parameters and generate parts and an assembly"),Ui("一级减速器建模","One-stage model"),(int)ToolbarIcons.Command.OneStageModel,"EditParameters","",2,3);
            int twoStageDesign=commandGroup.AddCommandItem2(Ui("二级减速器设计","Two-stage design"),-1,PluginLanguage.Text("从输入工况到两级齿轮、三轴校核、说明书和总装","Design two gear stages and three shafts, check results, and generate models and reports"),Ui("二级减速器设计","Two-stage design"),(int)ToolbarIcons.Command.TwoStageDesign,"TwoStageDesign","",3,3);
            int twoStage=commandGroup.AddCommandItem2(Ui("二级减速器建模","Two-stage model"),-1,PluginLanguage.Text("编辑二级减速器参数并生成零件和总装","Edit two-stage parameters and generate parts and an assembly"),Ui("二级减速器建模","Two-stage model"),(int)ToolbarIcons.Command.TwoStageModel,"TwoStage","",4,3);
            int import=commandGroup.AddCommandItem2(Ui("导入参数生成","Generate from JSON"),-1,PluginLanguage.Text("打开建模参数或设计项目","Open modeling parameters or a design project"),Ui("导入参数生成","Generate from JSON"),(int)ToolbarIcons.Command.Import,"Generate","",5,3);
            int remate=commandGroup.AddCommandItem2(Ui("仅装配","Assemble only"),-1,PluginLanguage.Text("复用现有一级或二级模型零件并输出干涉复核报告","Assemble existing reducer parts and generate an interference report"),Ui("仅装配","Assemble only"),(int)ToolbarIcons.Command.Assembly,"Remate","",6,3);
            int drawings=commandGroup.AddCommandItem2(Ui("工程图生成","Generate Drawings"),-1,Ui("从现有一级或二级减速器模型生成 SOLIDWORKS 工程图","Generate SOLIDWORKS drawings from existing one- or two-stage reducer models"),Ui("工程图生成","Generate Drawings"),(int)ToolbarIcons.Command.Drawings,"ExportDrawings","",7,3);
            int settings=commandGroup.AddCommandItem2(Ui("设置","Settings"),-1,PluginLanguage.Text("设置语言和默认输出目录，查看使用说明","Set the language and default output folder, or open the user guide"),Ui("设置","Settings"),(int)ToolbarIcons.Command.Settings,"Settings","",8,3);
            if(settings<0||drawings<0||design<0||editor<0||import<0||twoStage<0||twoStageDesign<0||remate<0) throw new Exception("AddCommandItem2 failed.");
            commandGroup.HasMenu=true; commandGroup.HasToolbar=true;
            if(!commandGroup.Activate()) throw new Exception("Command group activation failed.");
            int[] commands={commandGroup.get_CommandID(design),commandGroup.get_CommandID(editor),commandGroup.get_CommandID(twoStageDesign),commandGroup.get_CommandID(twoStage),commandGroup.get_CommandID(import),commandGroup.get_CommandID(remate),commandGroup.get_CommandID(drawings),commandGroup.get_CommandID(settings)};
            foreach(int type in new[]{1,2,3}) {
                var tab=manager.AddCommandTab(type,title);
                if(tab==null) throw new Exception("Cannot create command tab: "+type);
                var box=tab.AddCommandTabBox();
                if(!box.AddCommands(commands,new[]{2,2,2,2,2,2,2,2})) throw new Exception("Cannot add command tab button.");
                tab.Visible=true;
                if(app.ActiveDoc!=null && ((ModelDoc2)app.ActiveDoc).GetType()==type) tab.Active=true;
            }
            File.AppendAllText(Path.Combine(Generator.ProjectRoot(),"plugin-load.log"),"Single-stage and two-stage design/model command tabs created."+System.Environment.NewLine);
        }
        public bool DisconnectFromSW() {
            if (manager != null) {
                foreach(int type in new[]{1,2,3}) { RemoveReducerTabs(type); }
                manager.RemoveCommandGroup(240128);
            }
            manager = null; app = null; return true;
        }
        public string BuildLocation() { return typeof(ReducerAddin).Assembly.Location; }
        void LaunchWindow(string arguments) {
            try {
                if(designWindow!=null&&!designWindow.HasExited) {MessageBox.Show(PluginLanguage.Text("设计窗口已经打开，请切换到现有窗口。","A design window is already open. Switch to the existing window."),PluginLanguage.Text("减速器设计","Reducer Design"));return;}
                if(designWindow!=null){designWindow.Dispose();designWindow=null;}
                string root=Generator.ProjectRoot(),latest=Path.Combine(root,"latest-build.txt");
                string build=File.Exists(latest)?File.ReadAllText(latest).Trim():Path.GetDirectoryName(BuildLocation());
                if(!Path.IsPathRooted(build))build=Path.Combine(root,build);
                string launcher=Path.Combine(build,"ReducerLauncher.exe");
                if(!File.Exists(launcher))throw new FileNotFoundException(PluginLanguage.Text("设计入口不完整，请重新运行 build.ps1。","The design launcher is missing. Run build.ps1 again."),launcher);
                // CreateNoWindow suppresses the console. The design form itself
                // must start normally; SW_HIDE can also hide its first window.
                designWindow=Process.Start(new ProcessStartInfo{FileName=launcher,Arguments=arguments,WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Normal});
            }catch(Exception ex){MessageBox.Show(PluginLanguage.ErrorText(ex.Message),PluginLanguage.Text("减速器设计","Reducer Design"),MessageBoxButtons.OK,MessageBoxIcon.Error);}
        }
        public void Design() {LaunchWindow("--design");}
        public void EditParameters() {LaunchWindow("--editor");}
        public void TwoStage() {LaunchWindow("--editor \""+Path.Combine(Generator.ProjectRoot(),"parameters_two_stage.json")+"\"");}
        public void TwoStageDesign() {LaunchWindow("--two-design");}
        static string Preference(string name) {
            return Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),"ReducerSW",name);
        }
        internal static string ReadPreference(string name) {
            string path=Preference(name);
            return File.Exists(path)?File.ReadAllText(path).Trim():"";
        }
        string Ui(string chinese,string english) {
            return PluginLanguage.Text(chinese,english);
        }
        bool englishUi { get { return PluginLanguage.English; } }
        void RemoveReducerTabs(int type) {
            foreach(string title in new[]{"减速器生成器","Reducer Generator"}) {
                var tab=manager.GetCommandTab(type,title);
                if(tab!=null)manager.RemoveCommandTab(tab);
            }
        }
        public static string DefaultOutputDirectory(string fallback) {
            string path=ReadPreference("output-directory.txt");
            return Directory.Exists(path)?path:fallback;
        }
        public void Settings() {
            try {
                string languagePath=Preference("ui-language.txt");
                using(var font=new System.Drawing.Font("Microsoft YaHei UI",11))
                using(var form=new Form {
                    Text=PluginLanguage.Text("插件设置","Settings"),ClientSize=new System.Drawing.Size(660,210),
                    MinimumSize=new System.Drawing.Size(560,215),StartPosition=FormStartPosition.CenterScreen,
                    Font=font,AutoScaleDimensions=new System.Drawing.SizeF(96,96),AutoScaleMode=AutoScaleMode.Dpi
                }) {
                    ToolbarIcons.ApplyWindowIcon(form);
                    var content=new TableLayoutPanel {Dock=DockStyle.Fill,Padding=new Padding(16),
                        ColumnCount=1,RowCount=5,AutoScroll=true};
                    content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
                    for(int row=0;row<content.RowCount;row++)content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    var uiLanguage=new ComboBox {Anchor=AnchorStyles.Left|AnchorStyles.Right,Margin=new Padding(3,4,3,10),DropDownStyle=ComboBoxStyle.DropDownList};
                    uiLanguage.Items.AddRange(new object[]{Ui("简体中文","Simplified Chinese"),Ui("英语","English")});
                    uiLanguage.SelectedIndex=englishUi?1:0;
                    var output=new TextBox {Dock=DockStyle.Fill,Text=ReadPreference("output-directory.txt")};
                    var browse=new Button {AutoSize=true,Text=PluginLanguage.Text("浏览","Browse")};
                    var outputRow=new TableLayoutPanel {Dock=DockStyle.Top,AutoSize=true,ColumnCount=2};
                    outputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
                    outputRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                    outputRow.Controls.Add(output,0,0);
                    outputRow.Controls.Add(browse,1,0);
                    browse.Click+=(sender,args)=>{
                        using(var picker=new FolderBrowserDialog()) {
                            if(Directory.Exists(output.Text))picker.SelectedPath=output.Text;
                            if(picker.ShowDialog(form)==DialogResult.OK)output.Text=picker.SelectedPath;
                        }
                    };

                    var actions=new TableLayoutPanel {Dock=DockStyle.Top,AutoSize=true,ColumnCount=4,RowCount=1,Margin=new Padding(0,10,0,0)};
                    actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                    actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
                    actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                    actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                    var help=new Button {AutoSize=true,Text=PluginLanguage.Text("使用说明","User guide")};
                    help.Click+=(sender,args)=>ShowUsage(form);
                    var save=new Button {AutoSize=true,Text=PluginLanguage.Text("保存","Save"),DialogResult=DialogResult.OK};
                    var cancel=new Button {AutoSize=true,Text=PluginLanguage.Text("取消","Cancel"),DialogResult=DialogResult.Cancel};
                    foreach(var button in new[]{help,cancel,save}) {
                        button.Padding=new Padding(12,5,12,5);
                        button.Dock=DockStyle.Fill;
                    }
                    actions.Controls.Add(help,0,0);
                    actions.Controls.Add(cancel,2,0);
                    actions.Controls.Add(save,3,0);
                    content.Controls.Add(new Label {AutoSize=true,Text=PluginLanguage.Text("插件和生成文件语言","Add-in and generated file language")},0,0);
                    content.Controls.Add(uiLanguage,0,1);
                    content.Controls.Add(new Label {AutoSize=true,Text=PluginLanguage.Text("默认输出目录（留空使用原位置）","Default output folder (leave blank to use the usual location)")},0,2);
                    content.Controls.Add(outputRow,0,3);
                    content.Controls.Add(actions,0,4);
                    form.Controls.Add(content);
                    form.AcceptButton=save;
                    form.CancelButton=cancel;
                    form.Shown+=(sender,args)=>{
                        // Native combo boxes can grow after handle creation in the SOLIDWORKS DPI context.
                        content.SuspendLayout();
                        try {
                            int line=System.Windows.Forms.TextRenderer.MeasureText("Ag 中文",form.Font).Height;
                            int minimumHeight=content.Padding.Vertical+line;
                            for(int row=0;row<content.RowCount;row++) {
                                var control=content.GetControlFromPosition(0,row);
                                int height=Math.Max(control.Height,control.GetPreferredSize(System.Drawing.Size.Empty).Height);
                                if(control is ComboBox)height=Math.Max(height,line*2);
                                int rowHeight=height+Math.Max(control.Margin.Vertical,line/3);
                                content.RowStyles[row].SizeType=SizeType.Absolute;
                                content.RowStyles[row].Height=rowHeight;
                                minimumHeight+=rowHeight;
                            }
                            int available=System.Windows.Forms.Screen.FromControl(form).WorkingArea.Height;
                            int desired=minimumHeight+form.Height-form.ClientSize.Height;
                            form.Height=Math.Min(Math.Max(form.MinimumSize.Height,desired),available);
                        } finally {content.ResumeLayout(true);}
                        uiLanguage.Focus();
                    };
                    form.FormClosing+=(sender,args)=>{
                        if(form.DialogResult==DialogResult.OK&&output.Text.Trim().Length>0&&!Directory.Exists(output.Text.Trim())) {
                            args.Cancel=true;
                            MessageBox.Show(form,PluginLanguage.Text("请选择已存在的文件夹。","Choose an existing folder."),PluginLanguage.Text("设置","Settings"));
                        }
                    };
                    if(form.ShowDialog()!=DialogResult.OK)return;
                    Directory.CreateDirectory(Path.GetDirectoryName(languagePath));
                    File.WriteAllText(Preference("output-directory.txt"),output.Text.Trim());
                    File.WriteAllText(languagePath,uiLanguage.SelectedIndex==1?"en":"zh");
                    if(englishUi!=(uiLanguage.SelectedIndex==1)) {
                        PluginLanguage.Reload();
                        RefreshCommands();
                    }
                }
            } catch(Exception error) { MessageBox.Show(PluginLanguage.ErrorText(error.Message),PluginLanguage.Text("插件设置","Settings")); }
        }
        static void ShowUsage(IWin32Window owner) {
            using(var font=new System.Drawing.Font("Microsoft YaHei UI",11))
            using(var guide=new Form {
                Text=PluginLanguage.Text("插件使用说明","Add-in User Guide"),Font=font,ClientSize=new System.Drawing.Size(610,420),
                StartPosition=FormStartPosition.CenterParent,AutoScaleMode=AutoScaleMode.Dpi,
                AutoScaleDimensions=new System.Drawing.SizeF(96,96)
            }) {
                ToolbarIcons.ApplyWindowIcon(guide);
                var text=new TextBox {Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,WordWrap=true,
                    ScrollBars=ScrollBars.Vertical,Text=String.Join(System.Environment.NewLine,new[]{
                        PluginLanguage.Text("设计与校核","Design and checks"),
                        PluginLanguage.Text("选择「一级减速器设计」或「二级减速器设计」，填写工况并计算。复核结果后可保存设计项目或导出说明书。","Open One-stage design or Two-stage design, enter operating conditions, and calculate. Review the results before saving a project or exporting a report."),
                        "",
                        PluginLanguage.Text("生成模型","Generate models"),
                        PluginLanguage.Text("点「导入参数生成」，打开建模参数 JSON 或设计项目，核对参数后生成零件和总装。也可从一级或二级建模入口开始。","Choose Generate from JSON, open a parameter file or design project, and review parameters before generating parts and an assembly."),
                        "",
                        PluginLanguage.Text("仅装配","Assemble only"),
                        PluginLanguage.Text("选择含 parameters.json 和现有 SOLIDWORKS 零件的目录。插件识别级数，生成新总装并输出干涉复核报告。","Choose a folder with parameters.json and existing SOLIDWORKS parts. The add-in detects the stage count, builds a new assembly, and writes an interference report."),
                        "",
                        PluginLanguage.Text("工程图生成","Generate drawings"),
                        PluginLanguage.Text("选择已有一级或二级模型的生成目录。插件按 SOLIDWORKS 工程图模板输出 .SLDDRW。交付前请复核视图和标注。","Choose a generated model folder to create editable SOLIDWORKS drawings (.SLDDRW). Review the views and dimensions before delivery.")
                    })};
                var close=new Button {Dock=DockStyle.Bottom,AutoSize=true,Text=PluginLanguage.Text("关闭","Close"),DialogResult=DialogResult.Cancel};
                guide.Controls.Add(text);
                guide.Controls.Add(close);
                guide.CancelButton=close;
                guide.Shown+=(sender,args)=>close.Focus();
                guide.ShowDialog(owner);
            }
        }
        public void ExportDrawings() { LaunchWindow("--drawing-window"); }
        public void Remate() {
            LaunchWindow("--remate-window");
        }
        public void Generate() {
            try {
                string root = Generator.ProjectRoot();
                using (var picker = new OpenFileDialog { Title=PluginLanguage.Text("选择建模参数或设计项目","Choose modeling parameters or a design project"), Filter=PluginLanguage.Text("减速器参数或设计项目 (*.json)|*.json","Reducer parameters or design project (*.json)|*.json"), InitialDirectory=root }) {
                    if (picker.ShowDialog() != DialogResult.OK) return;
                    // Open the current build so subsequent design updates do not
                    // depend on the assembly cached inside the SW process.
                    LaunchWindow("--editor \""+picker.FileName+"\"");
                }
            } catch (Exception ex) { MessageBox.Show(ex.ToString(), "Generation failed"); }
        }
        [ComRegisterFunction]
        public static void Register(Type type) {
            // Per-user COM registration permits explicit loading without administrator access.
            string id = "{" + type.GUID.ToString().ToUpperInvariant() + "}";
            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\CLSID\" + id + @"\InprocServer32")) {
                key.SetValue("", "mscoree.dll"); key.SetValue("ThreadingModel", "Both");
                key.SetValue("Class", type.FullName); key.SetValue("Assembly", type.Assembly.FullName);
                key.SetValue("RuntimeVersion", "v4.0.30319"); key.SetValue("CodeBase", new Uri(type.Assembly.Location).ToString());
                using(var version=key.CreateSubKey(type.Assembly.GetName().Version.ToString())) {
                    version.SetValue("Class",type.FullName); version.SetValue("Assembly",type.Assembly.FullName);
                    version.SetValue("RuntimeVersion","v4.0.30319"); version.SetValue("CodeBase",new Uri(type.Assembly.Location).ToString());
                }
            }
            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\CLSID\" + id + @"\ProgId")) key.SetValue("", "ReducerSW.Addin");
            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\ReducerSW.Addin\CLSID")) key.SetValue("", id);
        }
    }
    public class Segment { public double diameter {get;set;} public double length {get;set;} }
    public class Keyway { public int? segment_index {get;set;} public double start {get;set;} public double length {get;set;} public double width {get;set;} public double depth {get;set;} public double diameter {get;set;} }
    public class Cover { public double outer_diameter {get;set;} public double step_diameter {get;set;} public double inner_recess_diameter {get;set;} public double total_thickness {get;set;} public double step_height {get;set;} public double recess_depth {get;set;} }
    public class Ring { public string name {get;set;} public double outer_diameter {get;set;} public double inner_diameter {get;set;} public double thickness {get;set;} public double chamfer {get;set;} }
    public class ThroughCover { public string name {get;set;} public double[][] outer_steps {get;set;} public double[][] inner_steps {get;set;} public double seal_bore_diameter {get;set;} public int? seal_shaft_segment_index {get;set;} }
    public class RotaryPart { public string name {get;set;} public double[][] section {get;set;} }
    public class AssemblyDatum { public double low_center_x {get;set;} public double high_center_x {get;set;} public double axis_height {get;set;} public double boss_depth {get;set;} public double mesh_center_y {get;set;} public double low_bearing_width {get;set;} public double high_bearing_width {get;set;} public string source {get;set;} }
    public class Parameters { public int schema_version {get;set;} public int hardware_version {get;set;} public string units {get;set;} public Segment[] shaft_segments {get;set;} public Keyway[] keyways {get;set;} public Cover blank_cover {get;set;} public Cover high_blank_cover {get;set;} public Ring[] accessories {get;set;} public ThroughCover[] through_covers {get;set;} public RotaryPart[] rotary_parts {get;set;} public AssemblyDatum assembly_layout {get;set;} public GearTrainSpec gears {get;set;} public BearingSpec[] bearings {get;set;} public AuxiliarySpec[] auxiliary {get;set;} public HousingSpec housing {get;set;} public TwoStageSpec two_stage {get;set;} public string[] migration_notes {get;set;} }

    public static partial class Generator {
        static HashSet<IntPtr> generationDocuments;
        static IntPtr DocumentIdentity(object document) {
            IntPtr identity=Marshal.GetIUnknownForObject(document);
            Marshal.Release(identity);return identity;
        }
        public static string DefaultParameters() {
            string root=ProjectRoot();string full=Path.Combine(root,"parameters_v4.json");if(File.Exists(full))return full;string newest=Path.Combine(root,"parameters_v3.json");if(File.Exists(newest))return newest;string next=Path.Combine(root,"parameters_v2.json");
            return File.Exists(next)?next:Path.Combine(root,"parameters.json");
        }
        public static string ProjectRoot() {
            var folder=new DirectoryInfo(Path.GetDirectoryName(typeof(Generator).Assembly.Location));
            while(folder!=null) { if(File.Exists(Path.Combine(folder.FullName,"design_bridge.py"))) return folder.FullName; folder=folder.Parent; }
            throw new Exception("Cannot locate plugin project folder.");
        }
        static double M(double mm) { return mm / 1000.0; }
        static void Positive(double value) { if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) throw new ArgumentException("Dimensions must be finite and positive."); }
        public static void Validate(Parameters p) {
            if(p!=null&&p.schema_version==5) {
                if(p.units!="mm"||p.two_stage==null)throw new ArgumentException(PluginLanguage.Text("二级参数需要 schema_version=5、mm 单位和 two_stage 数据。","Two-stage parameters require schema version 5, millimeter units, and two-stage data."));
                ValidateTwoStage(p.two_stage);return;
            }
            if (p == null || p.schema_version<1 || p.schema_version>4 || p.units != "mm" || p.shaft_segments == null || p.shaft_segments.Length == 0 || p.blank_cover == null || p.keyways == null) throw new ArgumentException(PluginLanguage.Text("参数格式不完整：需要毫米单位、轴段、键槽和低速轴闷盖。","Parameters require millimeter units, shaft segments, keyways, and a low-speed blind cover."));
            foreach (var s in p.shaft_segments) { Positive(s.diameter); Positive(s.length); }
            foreach(var c in new[]{p.blank_cover,p.high_blank_cover}) {
            if(c==null) continue;
            foreach (double v in new [] {c.outer_diameter,c.step_diameter,c.inner_recess_diameter,c.total_thickness,c.step_height,c.recess_depth}) Positive(v);
            if (c.inner_recess_diameter >= Math.Min(c.outer_diameter,c.step_diameter) || c.step_height >= c.total_thickness || c.recess_depth >= c.total_thickness-c.step_height) throw new ArgumentException("Invalid cover proportions.");
            }
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"driven_shaft","low_blank_cover","high_blank_cover","prototype_exploded","parameters"};
            foreach(var r in p.accessories??new Ring[0]) {
                Positive(r.outer_diameter); Positive(r.inner_diameter); Positive(r.thickness);
                RegisterName(names,r.name);
                if(r.inner_diameter>=r.outer_diameter || double.IsNaN(r.chamfer) || double.IsInfinity(r.chamfer) || r.chamfer<0 || r.chamfer>=Math.Min(r.thickness/2,(r.outer_diameter-r.inner_diameter)/4)) throw new ArgumentException(PluginLanguage.Text("附件内外径、厚度或倒角不合理：","Invalid accessory diameters, thickness, or chamfer: ")+r.name);
            }
            ValidateRotaryParts(p,names);
            foreach(var bearing in p.bearings??new BearingSpec[0]){ValidateBearing(bearing);RegisterName(names,bearing.name);}
            if(p.gears!=null){ValidateGearTrain(p.gears);RegisterName(names,"drive_gear_shaft");RegisterName(names,"driven_gear");if(p.shaft_segments.Length<2)throw new ArgumentException(PluginLanguage.Text("齿轮定位至少需要两个低速轴段。","Gear placement requires at least two low-speed shaft segments."));if(Math.Abs(p.gears.driven_bore-p.shaft_segments[1].diameter)>1e-7)throw new ArgumentException(PluginLanguage.Text("从动齿轮孔径必须匹配低速轴第二段。","The driven gear bore must match the second low-speed shaft segment."));}
            ValidateAuxiliary(p.auxiliary,names);
            if(p.housing!=null){ValidateHousing(p.housing);RegisterName(names,"housing");RegisterName(names,"cover");}
            ValidateAssemblyInterfaces(p);
            if(p.hardware_version!=0&&p.hardware_version!=1)throw new ArgumentException(PluginLanguage.Text("不支持的一级标准件版本。","Unsupported one-stage hardware version."));
            if(p.hardware_version==1)ValidateHardwareInterfaces(p);
            if(p.assembly_layout!=null) {
                if(p.shaft_segments.Length<2)throw new ArgumentException(PluginLanguage.Text("总装定位至少需要两个低速轴段。","Assembly placement requires at least two low-speed shaft segments."));
                var a=p.assembly_layout;Positive(a.axis_height);Positive(a.boss_depth);Positive(a.low_bearing_width);Positive(a.high_bearing_width);
                foreach(double v in new[]{a.low_center_x,a.high_center_x,a.mesh_center_y})if(double.IsNaN(v)||double.IsInfinity(v))throw new ArgumentException(PluginLanguage.Text("装配定位坐标必须有限。","Assembly coordinates must be finite."));
                if(a.low_center_x<=a.high_center_x)throw new ArgumentException(PluginLanguage.Text("低速轴中心必须位于高速轴中心右侧。","The low-speed shaft center must be to the right of the high-speed shaft center."));
            }
            foreach (var k in p.keyways) {
                Positive(k.length); Positive(k.width); Positive(k.depth); Positive(k.diameter);
                if (k.length <= k.width || k.width>=k.diameter || k.depth >= k.diameter/2 || double.IsNaN(k.start) || double.IsInfinity(k.start) || k.start < 0) throw new ArgumentException(PluginLanguage.Text("键槽长度必须大于宽度，且宽度、深度必须适合对应轴径。","Keyway length must exceed its width, and its width and depth must fit the shaft diameter."));
                double start = 0; bool found = false;
                foreach (var s in p.shaft_segments) {
                    if (k.start >= start-1e-8 && k.start+k.length <= start+s.length+1e-8 && Math.Abs(k.diameter-s.diameter)<1e-8) found=true;
                    start += s.length;
                }
                if (!found) throw new ArgumentException("Keyway is not contained in its shaft segment.");
            }
        }
        static ModelDoc2 NewDocument(SldWorks app, int kind, string name) {
            GenerationControl.Checkpoint(PluginLanguage.Text("正在生成：","Generating: ")+ModelPresentation.Name(name));
            string template = app.GetDocumentTemplate(kind, "", 0, 0, 0);
            if (String.IsNullOrEmpty(template) || !File.Exists(template)) throw new Exception("Set a default part/assembly template in SOLIDWORKS first.");
            var doc = (ModelDoc2)app.NewDocument(template, 0, 0, 0);
            if (doc == null) throw new Exception("Cannot create document: " + template);
            if(generationDocuments!=null)generationDocuments.Add(DocumentIdentity(doc));
            return doc;
        }
        static Feature FrontPlane(ModelDoc2 doc) {
            Feature f = (Feature)doc.FirstFeature();
            while (f != null) { if (f.GetTypeName2() == "RefPlane") return f; f = (Feature)f.GetNextFeature(); }
            throw new Exception("Template has no reference plane.");
        }
        static void BeginSketch(ModelDoc2 doc) {
            doc.ClearSelection2(true);
            if (!FrontPlane(doc).Select2(false, 0)) throw new Exception("Cannot select front plane.");
            doc.SketchManager.InsertSketch(true);
            doc.SketchManager.AddToDB = true;
        }
        static Feature Revolve(ModelDoc2 doc, double[][] points, string name, bool ring=false) {
            BeginSketch(doc);
            var sm = doc.SketchManager;
            var lines = new List<SketchSegment>();
            var edges = new List<double[][]>(Edges(points));
            foreach (var pair in edges) lines.Add(sm.CreateLine(M(pair[0][0]),M(pair[0][1]),0,M(pair[1][0]),M(pair[1][1]),0));
            var axis = sm.CreateCenterLine(-.01,0,0,M(points[points.Length-2][0])+.01,0,0);
            var verticalAxis=sm.CreateCenterLine(0,-.01,0,0,.1,0);
            sm.AddToDB = false;
            doc.ClearSelection2(true); axis.Select4(false,null); doc.SketchAddConstraints("sgFIXED");
            doc.ClearSelection2(true); verticalAxis.Select4(false,null); doc.SketchAddConstraints("sgFIXED");
            doc.ClearSelection2(true); ((SketchPoint)((SketchLine)lines[0]).GetStartPoint2()).Select4(false,null); verticalAxis.Select4(true,null); doc.SketchAddConstraints("sgCOINCIDENT");
            int axial = 0, radial = 0;
            for (int i=0;i<lines.Count;i++) {
                var a=edges[i][0]; var b=edges[i][1];
                doc.ClearSelection2(true); lines[i].Select4(false,null);
                bool horizontal=Math.Abs(a[1]-b[1])<1e-9;
                doc.SketchAddConstraints(horizontal ? "sgHORIZONTAL2D" : "sgVERTICAL2D");
                // Leave the closing base line undimensioned to avoid a redundant total length.
                if(horizontal && a[1]==0) {
                    doc.ClearSelection2(true); lines[i].Select4(false,null); axis.Select4(true,null); doc.SketchAddConstraints("sgCOLINEAR");
                    continue;
                }
                if((!horizontal && b[1]==0) || (ring && i>=2)) continue;
                doc.ClearSelection2(true); lines[i].Select4(false,null);
                DisplayDimension display=horizontal
                    ? (DisplayDimension)doc.AddHorizontalDimension2(M((a[0]+b[0])/2),M(Math.Max(a[1],b[1])+8+axial*2),0)
                    : (DisplayDimension)doc.AddVerticalDimension2(M(a[0]-8-radial*2),M((a[1]+b[1])/2),0);
                if(display==null) throw new Exception("Cannot add editable profile dimension.");
                var dimension=(Dimension)display.GetDimension2(0);
                dimension.Name=horizontal ? "Axial_"+(++axial) : "Radial_"+(++radial);
            }
            if(ring) {
                doc.ClearSelection2(true); lines[lines.Count-1].Select4(false,null); axis.Select4(true,null);
                var inner=(DisplayDimension)doc.AddVerticalDimension2(-.01,M(points[0][1]/2),0);
                if(inner==null) throw new Exception("Cannot dimension ring bore radius.");
                ((Dimension)inner.GetDimension2(0)).Name="BoreRadius";
            }
            if(sm.ActiveSketch.GetConstrainedStatus()!=(int)swConstrainedStatus_e.swFullyConstrained) throw new Exception(PluginLanguage.Text("旋转轮廓未完全约束：","The revolved profile is underdefined: ")+name);
            var sketch = (Feature)sm.ActiveSketch;
            sm.AddToDB = false; sm.InsertSketch(true);
            doc.ClearSelection2(true);
            sketch.Select2(false,0);
            var selection = ((SelectionMgr)doc.SelectionManager).CreateSelectData(); selection.Mark=16;
            if (!axis.Select4(true,selection)) throw new Exception("Cannot select revolve axis.");
            Feature feature=doc.FeatureManager.FeatureRevolve2(true,true,false,false,false,false,0,0,Math.PI*2,0,false,false,0,0,0,0,0,true,true,true);
            if(feature==null) throw new Exception("Revolve failed: "+name);
            ModelPresentation.NameCreated(feature,name); ModelPresentation.NameCreated(sketch,name+"_Profile");
            return feature;
        }
        static IEnumerable<double[][]> Edges(double[][] points) {
            for(int i=0;i<points.Length;i++) {
                var a=points[i]; var b=points[(i+1)%points.Length];
                if(Math.Abs(a[0]-b[0])+Math.Abs(a[1]-b[1])>1e-9) yield return new [] {a,b};
            }
        }
        static void KeySlot(ModelDoc2 doc, Keyway k, int index) {
            BeginSketch(doc);
            var sm=doc.SketchManager;
            double a=M(k.start+k.width/2), b=M(k.start+k.length-k.width/2), r=M(k.width/2);
            sm.CreateLine(a,r,0,b,r,0);
            sm.CreateArc(b,0,0,b,r,0,b,-r,0,-1);
            sm.CreateLine(b,-r,0,a,-r,0);
            sm.CreateArc(a,0,0,a,-r,0,a,r,0,-1);
            var sketch=(Feature)sm.ActiveSketch;
            sm.AddToDB=false; sm.InsertSketch(true);
            doc.ClearSelection2(true); sketch.Select2(false,0);
            // Sketch on XY; start above shaft and cut toward -Z to the keyway floor.
            var feature=doc.FeatureManager.FeatureCut3(true,false,false,0,0,M(k.depth+1),0,false,false,false,false,0,0,false,false,false,false,false,true,true,true,true,false,3,M(k.diameter/2+1),false);
            if(feature==null) throw new Exception("Keyway cut failed: "+index);
            ModelPresentation.NameCreated(feature,"Keyway_"+index); ModelPresentation.NameCreated(sketch,"Keyway_"+index+"_Profile");
        }
        static void Save(ModelDoc2 doc,string path) {
            string name=ModelPresentation.Name(path);
            GenerationControl.Checkpoint(PluginLanguage.Text("正在保存：","Saving: ")+name);
            if(!doc.EditRebuild3()) throw new Exception("Rebuild failed: "+path);
            ModelPresentation.Apply(doc,path);
            Feature feature=(Feature)doc.FirstFeature();
            while(feature!=null) {
                bool warning; int code=feature.GetErrorCode2(out warning);
                if(code!=0 && !warning) throw new Exception(PluginLanguage.Text("特征重建失败：","Feature rebuild failed: ")+feature.Name+PluginLanguage.Text("，错误码 ",", error code ")+code);
                feature=(Feature)feature.GetNextFeature();
            }
            doc.ViewZoomtofit2();
            int errors=0,warnings=0;
            if(!doc.Extension.SaveAs(path,0,1,null,ref errors,ref warnings) || errors!=0) throw new Exception("Save failed: "+path+" errors="+errors+" warnings="+warnings);
            GenerationControl.Checkpoint(PluginLanguage.Text("已保存：","Saved: ")+name);
        }
        // 一次生成会创建二十多个零件文档和一个总装文档。Save 只存不关，这些文档会一直占用
        // 内存和 GDI 句柄；累积几轮之后 SW 就会因内存不足报错、甚至直接崩溃（RPC 服务器不可用）。
        // 所以统一"存完即关"：体积与实体数量在关闭之前取好，之后只保留文件路径。
        static void SaveAndClose(SldWorks app,ModelDoc2 doc,string path) {
            try {Save(doc,path);}
            finally {app.CloseDoc(doc.GetTitle());}
        }
        static string SaveWithMetrics(SldWorks app,ModelDoc2 doc,string path,List<object> metrics,bool allowMultipleBodies=false) {
            try {
                Save(doc,path);
                metrics.Add(Metrics(doc,path,allowMultipleBodies));
                return path;
            } finally {app.CloseDoc(doc.GetTitle());}
        }
        static object Metrics(ModelDoc2 doc,string path,bool allowMultipleBodies=false) {
            var bodies=(object[])((PartDoc)doc).GetBodies2(0,false);
            if(bodies==null || bodies.Length<1 || (!allowMultipleBodies&&bodies.Length!=1)) throw new Exception(PluginLanguage.Text("生成零件实体数量不符合预期：","Unexpected solid body count: ")+path);
            doc.ClearSelection2(true);int status;
            var mass=(double[])doc.Extension.GetMassProperties2(2,out status,false);
            if(mass==null||mass.Length<4||status!=0)throw new Exception(PluginLanguage.Text("高精度体积计算失败：","High-precision volume calculation failed: ")+path+" status="+status);
            return new {file=Path.GetFileName(path),solid_bodies=bodies.Length,volume_mm3=mass[3]*1e9,multiple_bodies_allowed=allowMultipleBodies};
        }
        static string AvailableModelTemplate(string cachePath) {
            if(File.Exists(cachePath))return cachePath;
            string bundled=Path.Combine(ProjectRoot(),"assets","model-templates",
                Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(cachePath))),Path.GetFileName(cachePath));
            return File.Exists(bundled)?bundled:null;
        }

        static ModelDoc2 OpenOrBuildRevolvedBlank(SldWorks app,string name,string output,double[][] points,string featureName,bool ring=false) {
            var dimensions=new Dictionary<string,double>();
            int axial=0,radial=0,index=0;
            var topology=new System.Text.StringBuilder();
            double volume=0;
            foreach(var edge in Edges(points)) {
                var a=edge[0];var b=edge[1];
                double dx=b[0]-a[0],dr=b[1]-a[1];
                volume+=Math.PI*dx*(a[1]*a[1]+a[1]*b[1]+b[1]*b[1])/3;
                bool horizontal=Math.Abs(dr)<1e-9;
                topology.Append(horizontal?(dx>0?"r":"l"):(dr>0?"u":"d"));
                if(!(horizontal&&a[1]==0)&&!(!horizontal&&b[1]==0)&&!(ring&&index>=2))
                    dimensions.Add(horizontal?"Axial_"+(++axial):"Radial_"+(++radial),Math.Abs(horizontal?dx:dr));
                index++;
            }
            if(ring)dimensions.Add("BoreRadius",points[0][1]);
            var timer=Stopwatch.StartNew();
            bool useTemplate=System.Environment.GetEnvironmentVariable("REDUCER_DISABLE_TEMPLATES")!="1";
            string directory=Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
                "ReducerSW","revolve-templates-v1",PluginLanguage.English?"en":"zh");
            string template=Path.Combine(directory,featureName+"_"+topology+".SLDPRT");
            string path=ModelPresentation.OutputPath(output,name+".SLDPRT");
            string availableTemplate=PluginLanguage.English?(File.Exists(template)?template:null):AvailableModelTemplate(template);
            if(useTemplate&&availableTemplate!=null) {
                ModelDoc2 copy=null;
                bool copied=false;
                try {
                    GenerationControl.Checkpoint(PluginLanguage.Text("正在更新模板：","Updating template: ")+ModelPresentation.Name(name));
                    File.Copy(availableTemplate,path);
                    copied=true;
                    int errors=0,warnings=0;
                    copy=(ModelDoc2)app.OpenDoc6(path,1,(int)swOpenDocOptions_e.swOpenDocOptions_Silent,"",ref errors,ref warnings);
                    if(copy==null||errors!=0)throw new InvalidOperationException(PluginLanguage.Text("模板打开失败 ","Could not open template. Code ")+errors);
                    if(generationDocuments!=null)generationDocuments.Add(DocumentIdentity(copy));
                    var feature=(Feature)copy.FirstFeature();
                    while(feature!=null&&feature.GetTypeName2()!="Revolution")feature=(Feature)feature.GetNextFeature();
                    var profile=feature==null?null:(Feature)feature.GetFirstSubFeature();
                    if(profile==null)throw new InvalidOperationException(PluginLanguage.Text("未找到模板轮廓","Template profile not found."));
                    foreach(var dimension in dimensions)SetShaftTemplateDimension(copy,profile,dimension.Key,dimension.Value);
                    if(!copy.ForceRebuild3(false)||!MateFeatureHealthy(feature)||
                        Math.Abs(HVolume(copy)-Math.Abs(volume))>Math.Max(.01,Math.Abs(volume)*1e-6))
                        throw new InvalidOperationException(PluginLanguage.Text("模板重建或体积校验失败","Template rebuild or volume check failed."));
                    Console.WriteLine(name+": edited template in "+timer.ElapsedMilliseconds+" ms");
                    return copy;
                } catch(OperationCanceledException) {throw;}
                catch(Exception error) {
                    Console.WriteLine(name+": template fallback: "+error.Message);
                    if(copy!=null)app.CloseDoc(copy.GetTitle());
                    if(copied&&File.Exists(path))File.Delete(path);
                }
            }
            var doc=NewDocument(app,1,name);
            Revolve(doc,points,featureName,ring);
            if(useTemplate&&!File.Exists(template)) {
                try {
                    Directory.CreateDirectory(directory);
                    int errors=0,warnings=0;
                    int options=(int)(swSaveAsOptions_e.swSaveAsOptions_Silent|swSaveAsOptions_e.swSaveAsOptions_Copy);
                    if(!doc.Extension.SaveAs(template,0,options,null,ref errors,ref warnings)||errors!=0)
                        Console.WriteLine(name+": template seed failed "+errors);
                } catch(Exception error) {Console.WriteLine(name+": template seed failed: "+error.Message);}
            }
            Console.WriteLine(name+": generated by code in "+timer.ElapsedMilliseconds+" ms");
            return doc;
        }
        static string MakeCover(SldWorks app,Cover c,string name,string output,List<object> metrics) {
            double t=c.total_thickness-c.step_height;
            var doc=OpenOrBuildRevolvedBlank(app,name,output,new[]{new[]{0.0,c.inner_recess_diameter/2},new[]{0.0,c.outer_diameter/2},new[]{t,c.outer_diameter/2},new[]{t,c.step_diameter/2},new[]{c.total_thickness,c.step_diameter/2},new[]{c.total_thickness,0.0},new[]{c.recess_depth,0.0},new[]{c.recess_depth,c.inner_recess_diameter/2}},"BlankCover_Revolve");
            string path=ModelPresentation.OutputPath(output,name+".SLDPRT");return SaveWithMetrics(app,doc,path,metrics);
        }
        static string MakeRing(SldWorks app,Ring r,string output,List<object> metrics) {
            var doc=OpenOrBuildRevolvedBlank(app,r.name,output,new[]{new[]{0.0,r.inner_diameter/2},new[]{0.0,r.outer_diameter/2},new[]{r.thickness,r.outer_diameter/2},new[]{r.thickness,r.inner_diameter/2}},"Ring_Revolve",true);
            if(r.chamfer>0) {
                var bodies=(object[])((PartDoc)doc).GetBodies2(0,false);
                doc.ClearSelection2(true);int count=0;
                foreach(Edge edge in (object[])((Body2)bodies[0]).GetEdges()) {
                    if(((Curve)edge.GetCurve()).IsCircle()) {((Entity)edge).Select4(true,null);count++;}
                }
                if(count!=4) throw new Exception(PluginLanguage.Text("轴套倒角边识别失败。","Could not identify sleeve chamfer edges."));
                var chamfer=doc.FeatureManager.InsertFeatureChamfer(0,1,M(r.chamfer),Math.PI/4,0,0,0,0);
                if(chamfer==null) throw new Exception(PluginLanguage.Text("轴套倒角创建失败。","Could not create sleeve chamfers."));ModelPresentation.NameCreated(chamfer,"EndChamfers");
            }
            string path=ModelPresentation.OutputPath(output,r.name+".SLDPRT");return SaveWithMetrics(app,doc,path,metrics);
        }
        internal static string ChooseOutputDirectory(IWin32Window owner,string description,string initialDirectory) {
            initialDirectory=ReducerAddin.DefaultOutputDirectory(initialDirectory);
            using(var dialog=new FolderBrowserDialog {
                Description=description,
                SelectedPath=Directory.Exists(initialDirectory)?initialDirectory:Path.GetDirectoryName(initialDirectory),
                ShowNewFolderButton=true
            }) {
                return dialog.ShowDialog(owner)==DialogResult.OK?dialog.SelectedPath:null;
            }
        }
        internal static string ReportOutputDirectory(string parentDirectory) {
            return Path.Combine(parentDirectory,PluginLanguage.Text("说明书_","Design_report_")+DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")+"_"+Guid.NewGuid().ToString("N").Substring(0,6));
        }
        public static string Generate(SldWorks app,string parameterFile,string outputRoot) {
            return Generate(app,parameterFile,outputRoot,true);
        }
        public static string Generate(SldWorks app,string parameterFile,string outputRoot,bool addAssemblyMates) {
            using(var gate=new System.Threading.Mutex(false,@"Local\ReducerSW.NativeGeneration.6B5C4699")) {
                bool acquired=false;
                try {
                    try {acquired=gate.WaitOne(0);}catch(System.Threading.AbandonedMutexException){acquired=true;}
                    if(!acquired)throw new InvalidOperationException(PluginLanguage.Text("另一个窗口正在生成减速器模型，请等待本次生成完成后重试。","Another window is generating a reducer. Wait for that run to finish before retrying."));
                    using(GenerationControl.Start())return GenerateCore(app,parameterFile,outputRoot,addAssemblyMates);
                } finally {if(acquired)gate.ReleaseMutex();}
            }
        }
        static string MakeDrivenShaft(SldWorks app,Parameters p,string output,List<object> metrics,List<string> log) {
            var segments=p.shaft_segments;
            var steps=segments.Select((segment,index)=>index==0?segment.diameter/2:
                (segment.diameter-segments[index-1].diameter)/2).ToArray();
            string shape=String.Concat(steps.Select(step=>step>0?"p":step<0?"n":"z"));
            string templateFolder=Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
                "ReducerSW","shaft-templates-v1",PluginLanguage.English?"en":"zh");
            string template=Path.Combine(templateFolder,shape+".SLDPRT");
            string path=ModelPresentation.OutputPath(output,"driven_shaft.SLDPRT");
            var timer=Stopwatch.StartNew();
            ModelDoc2 shaft=null;
            bool reused=false;
            string availableTemplate=PluginLanguage.English?(File.Exists(template)?template:null):AvailableModelTemplate(template);
            if(System.Environment.GetEnvironmentVariable("REDUCER_DISABLE_TEMPLATES")!="1"&&steps.All(step=>Math.Abs(step)>1e-6)&&availableTemplate!=null) {
                try {
                    GenerationControl.Checkpoint(PluginLanguage.Text("正在更新从动轴模板尺寸","Updating driven shaft template dimensions"));
                    File.Copy(availableTemplate,path);
                    int errors=0,warnings=0;
                    shaft=(ModelDoc2)app.OpenDoc6(path,1,(int)swOpenDocOptions_e.swOpenDocOptions_Silent,"",ref errors,ref warnings);
                    if(shaft==null||errors!=0)throw new InvalidOperationException(PluginLanguage.Text("模板打开失败 ","Could not open template. Code ")+errors);
                    generationDocuments.Add(DocumentIdentity(shaft));
                    var feature=(Feature)shaft.FirstFeature();
                    while(feature!=null&&feature.GetTypeName2()!="Revolution")feature=(Feature)feature.GetNextFeature();
                    if(feature==null)throw new InvalidOperationException(PluginLanguage.Text("模板未找到旋转特征","The template has no revolve feature."));
                    var profile=(Feature)feature.GetFirstSubFeature();
                    if(profile==null)throw new InvalidOperationException(PluginLanguage.Text("模板未找到旋转轮廓","The template has no revolve profile."));
                    for(int index=0;index<segments.Length;index++) {
                        SetShaftTemplateDimension(shaft,profile,"Axial_"+(index+1),segments[index].length);
                        SetShaftTemplateDimension(shaft,profile,"Radial_"+(index+1),Math.Abs(steps[index]));
                    }
                    if(!shaft.ForceRebuild3(false)||!MateFeatureHealthy(feature))
                        throw new InvalidOperationException(PluginLanguage.Text("轴模板重建失败","Could not rebuild the shaft template."));
                    var bodies=((PartDoc)shaft).GetBodies2(0,false) as object[];
                    double volume=segments.Sum(segment=>Math.PI*Math.Pow(segment.diameter/2,2)*segment.length);
                    if(bodies==null||bodies.Length!=1||Math.Abs(HVolume(shaft)-volume)>Math.Max(.01,volume*1e-6))
                        throw new InvalidOperationException(PluginLanguage.Text("轴模板重建体积与设计参数不一致","Shaft template volume does not match the design parameters."));
                    for(int i=0;i<p.keyways.Length;i++)KeySlot(shaft,p.keyways[i],i+1);
                    Save(shaft,path);
                    reused=true;
                } catch(OperationCanceledException) {throw;}
                catch(Exception error) {
                    log.Add("Driven shaft template fallback: "+error.Message);
                    if(shaft!=null)app.CloseDoc(shaft.GetTitle());
                    shaft=null;
                    if(File.Exists(path))File.Delete(path);
                }
            }
            if(!reused) {
                shaft=NewDocument(app,1,"driven_shaft");
                var points=new List<double[]> {new[]{0.0,0.0},new[]{0.0,segments[0].diameter/2}};
                double x=0;
                foreach(var segment in segments) {
                    points.Add(new[]{x,segment.diameter/2});x+=segment.length;
                    points.Add(new[]{x,segment.diameter/2});
                }
                points.Add(new[]{x,0.0});
                Revolve(shaft,points.ToArray(),"DrivenShaft_Revolve");
                if(System.Environment.GetEnvironmentVariable("REDUCER_DISABLE_TEMPLATES")!="1"&&steps.All(step=>Math.Abs(step)>1e-6)&&!File.Exists(template)) {
                    try {
                        Directory.CreateDirectory(templateFolder);
                        int errors=0,warnings=0;
                        int options=(int)(swSaveAsOptions_e.swSaveAsOptions_Silent|swSaveAsOptions_e.swSaveAsOptions_Copy);
                        if(!shaft.Extension.SaveAs(template,0,options,null,ref errors,ref warnings)||errors!=0)
                            log.Add("Driven shaft template seed failed: "+errors);
                    } catch(Exception error) {log.Add("Driven shaft template seed failed: "+error.Message);}
                }
                for(int i=0;i<p.keyways.Length;i++)KeySlot(shaft,p.keyways[i],i+1);
                Save(shaft,path);
            }
            metrics.Add(Metrics(shaft,path));
            app.CloseDoc(shaft.GetTitle());
            log.Add("Driven shaft: "+(reused?"edited template":"generated by code")+" in "+timer.ElapsedMilliseconds+" ms.");
            return path;
        }

        static void SetShaftTemplateDimension(ModelDoc2 shaft,Feature profile,string name,double millimeters) {
            var dimension=shaft.Parameter(name+"@"+profile.Name) as Dimension;
            if(dimension==null||dimension.SetSystemValue3(M(millimeters),
                (int)swSetValueInConfiguration_e.swSetValue_InThisConfiguration,null)!=0)
                throw new InvalidOperationException(PluginLanguage.Text("无法更新轴模板尺寸 ","Could not update shaft template dimension")+name);
        }
        static string GenerateCore(SldWorks app,string parameterFile,string outputRoot,bool addAssemblyMates) {
            var json=new JavaScriptSerializer();
            var p=json.Deserialize<Parameters>(File.ReadAllText(parameterFile)); Validate(p);
            if(p.schema_version==5)return GenerateTwoStage(app,p,parameterFile,outputRoot,addAssemblyMates);
            if(p.hardware_version==1)SynchronizeImportedFlange(p);
            SynchronizeHighCoverRelief(p);
            Validate(p);
            // Unique output folders preserve previous generated and manually edited models.
            string output=Path.Combine(outputRoot,DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")+"_"+Guid.NewGuid().ToString("N").Substring(0,6));
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output,"parameters.json"),json.Serialize(p));
            var log=new List<string>();
            var metrics=new List<object>(); var partPaths=new List<string>();
            // Older generated documents may now contain user edits. Track only
            // this invocation's new documents, including an unsaved failed part.
            generationDocuments=new HashSet<IntPtr>();
            bool prompt=app.GetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate);
            app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate,false);
            try {
                var templates=new ModelTemplates(app,output,log);
                partPaths.AddRange(templates.Parts("one-shaft",new {p.shaft_segments,p.keyways},metrics,
                    ()=>new List<string>{MakeDrivenShaft(app,p,output,metrics,log)}));
                partPaths.AddRange(templates.Parts("one-low-blank",p.blank_cover,metrics,()=>new List<string>{MakeCover(app,p.blank_cover,"low_blank_cover",output,metrics)}));
                if(p.high_blank_cover!=null) partPaths.AddRange(templates.Parts("one-high-blank",p.high_blank_cover,metrics,()=>new List<string>{MakeCover(app,p.high_blank_cover,"high_blank_cover",output,metrics)}));
                foreach(var ring in p.accessories??new Ring[0]) partPaths.AddRange(templates.Parts("one-ring",ring,metrics,()=>new List<string>{MakeRing(app,ring,output,metrics)}));
                var fits=new List<object>();
                foreach(var through in p.through_covers??new ThroughCover[0]) {
                    partPaths.AddRange(templates.Parts("one-through-cover",through,metrics,()=>new List<string>{MakeThroughCover(app,through,output,metrics)}));
                    string sealName=through.name.Replace("_through_cover","_oil_seal");
                    var seal=new RotaryPart{name=sealName,section=OilSealSection(through)};
                    partPaths.AddRange(templates.Parts("one-oil-seal",seal,metrics,()=>new List<string>{MakeRotaryPart(app,seal,output,metrics)}));
                    fits.Add(CheckThroughFit(through));
                }
                foreach(var part in p.rotary_parts??new RotaryPart[0]) partPaths.AddRange(templates.Parts("one-rotary",part,metrics,()=>new List<string>{MakeRotaryPart(app,part,output,metrics)}));
                if(p.gears!=null)partPaths.AddRange(templates.Parts("one-gears",p.gears,metrics,()=>MakeGearTrain(app,p.gears,output,metrics),"gear_geometry.json"));
                foreach(var bearing in p.bearings??new BearingSpec[0])
                    partPaths.AddRange(templates.Parts("bearing",bearing,metrics,()=>MakeBearings(app,new[]{bearing},output,metrics)));
                foreach(var accessory in p.auxiliary??new AuxiliarySpec[0])
                    partPaths.AddRange(templates.Parts("auxiliary",accessory,metrics,()=>MakeAuxiliary(app,new[]{accessory},output,metrics)));
                if(p.housing!=null)partPaths.AddRange(templates.Parts("one-housing",p.housing,metrics,()=>MakeHousings(app,p.housing,output,metrics),"housing_migration_notes.json"));
                if(p.hardware_version==1) {
                    ValidateHardwareInterfaces(p);
                    partPaths.AddRange(templates.Parts("one-hardware",p.auxiliary.First(a=>a.name=="oil_level_cover"),metrics,
                        ()=>MakeHardware(app,p,output,metrics)));
                }
                var assembly=templates.Assembly("one-assembly",new {p,addAssemblyMates},partPaths,
                    ()=>CreateTotalAssembly(app,p,partPaths,output,addAssemblyMates));
                string layoutScope=OneStageLayoutScope(p,addAssemblyMates);
                log.Add("Saved one-stage reducer_assembly.SLDASM ("+layoutScope+").");
                File.WriteAllText(Path.Combine(output,"parts_manifest.json"),json.Serialize(new {schema_version=2,units="mm",parts=metrics,assembly=ModelPresentation.OutputFile("reducer_assembly.SLDASM"),component_count=assembly.instances.Count,instances=assembly.instances,top_level_mates=assembly.seal_mates,native_mates=assembly.native_mates,assembly_mates_added=addAssemblyMates,layout_scope=layoutScope}));
                File.WriteAllText(Path.Combine(output,"fit_report.json"),json.Serialize(new {schema_version=1,scope="local cover/shaft/seal dimensions; not full assembly interference analysis",checks=fits}));
                log.Add("Saved "+partPaths.Count+" native parts and "+assembly.instances.Count+" top-level components.");
                log.Add("Limitations: low-shaft chamfers and housing toroidal root relief are not migrated; some sketches remain underconstrained; bearings use reference internals.");
                File.WriteAllLines(Path.Combine(output,"generation.log"),log);
                return output;
            } catch(Exception ex) { log.Add(ex.ToString()); File.WriteAllLines(Path.Combine(output,"generation.log"),log); throw; }
            finally {
                app.SetUserPreferenceToggle((int)swUserPreferenceToggle_e.swInputDimValOnCreate,prompt);
                // The current output folder is unique. Close only documents owned
                // by this invocation; preserve previously open generated models.
                try {
                    foreach(object item in (app.GetDocuments() as object[])??new object[0]) {
                        var document=item as ModelDoc2;
                        if(document==null)continue;
                        string opened=document.GetPathName();
                        if(generationDocuments.Contains(DocumentIdentity(document))||(!String.IsNullOrEmpty(opened)&&opened.StartsWith(output+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))
                            app.CloseDoc(document.GetTitle());
                    }
                } catch(Exception cleanup) { log.Add("Document cleanup skipped: "+cleanup.Message); }
                generationDocuments=null;
                File.WriteAllLines(Path.Combine(output,"generation.log"),log);
            }
        }
    }
}
