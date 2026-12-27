using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace ReducerSW {
    public sealed class TwoStageEditor : Form {
        sealed class Entry { public object Target; public PropertyInfo Property; }
        string source;
        readonly Label summary;
        readonly CheckBox addMates=ParameterEditor.CreateMateOption(DockStyle.Bottom);
        readonly Parameters working;
        readonly TabControl tabs=new TabControl{Dock=DockStyle.Fill};
        readonly List<DataGridView> grids=new List<DataGridView>();
        public string SnapshotPath {get;private set;}
        public string ModelOutputRoot {get;private set;}
        public bool AddAssemblyMates {get{return addMates.Checked;}}
        public TwoStageEditor(string file) : this(file,false) {}
        public TwoStageEditor(string file,bool chooseOutputDirectory) {
            SuspendLayout();
            ToolbarIcons.ApplyWindowIcon(this);
            Text=PluginLanguage.Text("二级减速器 — 参数化建模","Two-stage reducer — Parametric modeling");
            Width=1080;Height=760;MinimumSize=new Size(760,550);StartPosition=FormStartPosition.CenterScreen;
            Font=new Font("Microsoft YaHei UI",10);
            working=new JavaScriptSerializer().Deserialize<Parameters>(File.ReadAllText(file));Generator.Validate(working);
            source=File.ReadAllText(file);
            BuildTables(working.two_stage);
            var note=new Label{Dock=DockStyle.Top,Height=78,Padding=new Padding(12,9,12,4),
                Text=PluginLanguage.Text("三根轴、键槽、两级齿轮副、轴承及箱体在各页编辑，尺寸单位为 mm。\n修改齿数、法面模数或螺旋角后点击“同步中心距”，再校验轴承座、齿轮孔和箱体净空。生成时另存参数快照。","Edit shafts, keys, gear pairs, bearings, and housing on the corresponding tabs. Dimensions are in mm.\nAfter changing tooth counts, normal module, or helix angle, synchronize center distances and validate bearing seats, bores, and housing clearance.")};
            summary=new Label{Dock=DockStyle.Bottom,Height=40,Padding=new Padding(12,8,12,4)};
            var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,FlowDirection=FlowDirection.RightToLeft,Padding=new Padding(8)};
            var cancel=ParameterEditor.ActionButton(PluginLanguage.Text("取消","Cancel"),100);cancel.DialogResult=DialogResult.Cancel;
            var generate=ParameterEditor.ActionButton(PluginLanguage.Text("生成模型","Generate model"),125);
            var save=ParameterEditor.ActionButton(PluginLanguage.Text("另存参数","Save parameters as"),110);
            var sync=ParameterEditor.ActionButton(PluginLanguage.Text("同步中心距","Sync center distances"),125);
            var validate=ParameterEditor.ActionButton(PluginLanguage.Text("校验参数","Validate parameters"),110);
            validate.Click+=(s,e)=>{try{UpdateSummary(Parse());MessageBox.Show(this,PluginLanguage.Text("二级参数校验通过。","Two-stage parameters passed validation."),PluginLanguage.Text("参数校验","Parameter validation"));}catch(Exception ex){MessageBox.Show(this,PluginLanguage.ErrorText(ex.Message),PluginLanguage.Text("参数校验","Parameter validation"));}};
            sync.Click+=(s,e)=>{try{var p=ReadTables();var spec=p.two_stage;if(spec==null||spec.shafts==null||spec.high_pair==null||spec.low_pair==null)throw new ArgumentException(PluginLanguage.Text("缺少 two_stage 参数。","Two-stage parameters are missing."));
                    var output=spec.shafts.First(x=>x.name=="output");var middle=spec.shafts.First(x=>x.name=="intermediate");var input=spec.shafts.First(x=>x.name=="input");
                    middle.center_x=output.center_x+spec.low_pair.module*(spec.low_pair.pinion_teeth+spec.low_pair.wheel_teeth)/(2*Math.Cos(spec.low_pair.helix_angle*Math.PI/180));
                    input.center_x=middle.center_x+spec.high_pair.module*(spec.high_pair.pinion_teeth+spec.high_pair.wheel_teeth)/(2*Math.Cos(spec.high_pair.helix_angle*Math.PI/180));
                    var integral=input.sections.Single(x=>x.kind=="gear");integral.diameter=spec.high_pair.module*(spec.high_pair.pinion_teeth/Math.Cos(spec.high_pair.helix_angle*Math.PI/180)-2.5);integral.length=spec.high_pair.pinion_width;
                    double before=0;foreach(var section in input.sections){if(section==integral)break;before+=section.length;}
                    double a=input.origin_y+input.axis_direction*before,b=input.origin_y+input.axis_direction*(before+integral.length);
                    spec.high_pair.pinion_start_y=Math.Min(a,b);
                    source=PrettyJson(new JavaScriptSerializer().Serialize(p));RefreshTables();UpdateSummary(p);
                }catch(Exception ex){MessageBox.Show(this,PluginLanguage.ErrorText(ex.Message),PluginLanguage.Text("同步中心距","Sync center distances"));}};
            save.Click+=(s,e)=>{try{Parse();using(var picker=new SaveFileDialog{Filter=PluginLanguage.Text("参数文件 (*.json)|*.json","Parameter files (*.json)|*.json"),FileName="two_stage_parameters.json"})if(picker.ShowDialog(this)==DialogResult.OK)File.WriteAllText(picker.FileName,source);}catch(Exception ex){MessageBox.Show(this,PluginLanguage.ErrorText(ex.Message),PluginLanguage.Text("参数校验","Parameter validation"));}};
            generate.Click+=(s,e)=>{try{
                    Parse();
                    if(chooseOutputDirectory) {
                        ModelOutputRoot=Generator.ChooseOutputDirectory(this,PluginLanguage.Text("选择模型保存目录。零件和总装会保存在新的子文件夹中。","Choose where to save the model. Parts and assembly will be saved in a new subfolder."),Path.Combine(Generator.ProjectRoot(),"output"));
                        if(ModelOutputRoot==null)return;
                    }
                    string folder=Path.Combine(Generator.ProjectRoot(),"parameter_sets");Directory.CreateDirectory(folder);
                    SnapshotPath=Path.Combine(folder,"two_stage_"+DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")+"_"+Guid.NewGuid().ToString("N").Substring(0,6)+".json");
                    File.WriteAllText(SnapshotPath,source);DialogResult=DialogResult.OK;Close();
                }catch(Exception ex){MessageBox.Show(this,PluginLanguage.ErrorText(ex.Message),PluginLanguage.Text("参数校验","Parameter validation"));}};
            buttons.Controls.Add(cancel);buttons.Controls.Add(generate);buttons.Controls.Add(save);buttons.Controls.Add(sync);buttons.Controls.Add(validate);
            Controls.Add(tabs);Controls.Add(summary);Controls.Add(addMates);Controls.Add(buttons);Controls.Add(note);CancelButton=cancel;
            UpdateSummary(Parse());
            AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
            ResumeLayout(false);
        }
        Parameters Deserialize(){return working;}
        Parameters Parse(){var p=ReadTables();Generator.Validate(p);source=PrettyJson(new JavaScriptSerializer().Serialize(p));return p;}
        static string Title(string name) {
            var labels=new Dictionary<string,string> {
                {"center_x",PluginLanguage.Text("中心 X","Center X")},{"origin_y",PluginLanguage.Text("轴向原点 Y","Axial origin Y")},{"axis_direction",PluginLanguage.Text("轴向方向","Axial direction")},
                {"diameter",PluginLanguage.Text("直径","Diameter")},{"length",PluginLanguage.Text("长度","Length")},{"start",PluginLanguage.Text("起点","Start")},{"width",PluginLanguage.Text("宽度","Width")},{"depth",PluginLanguage.Text("切入深度","Cut depth")},
                {"module",PluginLanguage.Text("法面模数","Normal module")},{"pressure_angle",PluginLanguage.Text("压力角（度）","Pressure angle (deg)")},{"helix_angle",PluginLanguage.Text("螺旋角（度）","Helix angle (deg)")},
                {"pinion_teeth",PluginLanguage.Text("小齿轮齿数","Pinion teeth")},{"wheel_teeth",PluginLanguage.Text("大齿轮齿数","Gear teeth")},
                {"pinion_width",PluginLanguage.Text("小齿轮齿宽","Pinion face width")},{"wheel_width",PluginLanguage.Text("大齿轮齿宽","Gear face width")},
                {"pinion_start_y",PluginLanguage.Text("小齿轮起点 Y","Pinion start Y")},{"wheel_start_y",PluginLanguage.Text("大齿轮起点 Y","Gear start Y")},
                {"pinion_bore",PluginLanguage.Text("小齿轮轴孔","Pinion bore")},{"wheel_bore",PluginLanguage.Text("大齿轮轴孔","Gear bore")},
                {"pinion_key_width",PluginLanguage.Text("小齿轮键槽宽","Pinion keyway width")},{"wheel_key_width",PluginLanguage.Text("大齿轮键槽宽","Gear keyway width")},
                {"pinion_key_depth",PluginLanguage.Text("小齿轮键槽深","Pinion keyway depth")},{"wheel_key_depth",PluginLanguage.Text("大齿轮键槽深","Gear keyway depth")},
                {"pinion_phase_deg",PluginLanguage.Text("小齿轮相位（度）","Pinion phase (deg)")},{"wheel_phase_deg",PluginLanguage.Text("大齿轮相位（度）","Gear phase (deg)")},
                {"catalog_name",PluginLanguage.Text("型号 / 说明","Model / description")},{"inner_diameter",PluginLanguage.Text("内径","Inner diameter")},{"outer_diameter",PluginLanguage.Text("外径","Outer diameter")},
                {"front_y",PluginLanguage.Text("前端 Y","Front Y")},{"rear_y",PluginLanguage.Text("后端 Y","Rear Y")},{"axis_height",PluginLanguage.Text("轴线高度","Shaft center height")},
                {"upper_height",PluginLanguage.Text("箱盖高度","Cover height")},{"floor_thickness",PluginLanguage.Text("箱底厚度","Floor thickness")},{"roof_thickness",PluginLanguage.Text("箱顶厚度","Roof thickness")},
                {"side_wall",PluginLanguage.Text("侧壁厚度","Side wall thickness")},{"front_wall",PluginLanguage.Text("前端壁厚度","Front wall thickness")},{"rear_wall",PluginLanguage.Text("后端壁厚度","Rear wall thickness")},
                {"x_min",PluginLanguage.Text("左边界 X","Left limit X")},{"x_max",PluginLanguage.Text("右边界 X","Right limit X")},{"y_min",PluginLanguage.Text("前边界 Y","Front limit Y")},{"y_max",PluginLanguage.Text("后边界 Y","Rear limit Y")},
                {"end_cover_thickness",PluginLanguage.Text("轴承端盖厚度","Bearing end cover thickness")}
            };
            return labels.ContainsKey(name)?labels[name]:name;
        }
        static string ShaftName(string name){return name=="input"?PluginLanguage.Text("输入轴","Input shaft"):name=="intermediate"?PluginLanguage.Text("中间轴","Intermediate shaft"):PluginLanguage.Text("输出轴","Output shaft");}
        DataGridView Page(string name) {
            var grid=new DataGridView{Dock=DockStyle.Fill,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,
                AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,
                ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize,
                AutoSizeRowsMode=DataGridViewAutoSizeRowsMode.AllCells};
            grid.DefaultCellStyle.WrapMode=DataGridViewTriState.True;
            grid.ColumnHeadersDefaultCellStyle.WrapMode=DataGridViewTriState.True;
            grid.DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleLeft;
            grid.DefaultCellStyle.Padding=new Padding(6,0,6,0);
            grid.ColumnHeadersDefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleLeft;
            grid.ColumnHeadersDefaultCellStyle.Padding=new Padding(3,5,3,5);
            grid.Columns.Add("item",PluginLanguage.Text("零件 / 位置","Part / position"));grid.Columns.Add("parameter",PluginLanguage.Text("参数","Parameter"));grid.Columns.Add("value",PluginLanguage.Text("数值","Value"));
            grid.Columns[0].ReadOnly=true;grid.Columns[1].ReadOnly=true;
            // DataGridView has no row-spanning cells. Paint consecutive equal
            // labels as one visual group while retaining all editable rows.
            grid.CellPainting+=PaintGroupedFirstColumn;
            grid.Scroll+=(s,e)=>grid.InvalidateColumn(0);
            var page=new TabPage(name);page.Controls.Add(grid);tabs.TabPages.Add(page);grids.Add(grid);return grid;
        }
        static void PaintGroupedFirstColumn(object sender,DataGridViewCellPaintingEventArgs e) {
            if(e.RowIndex<0||e.ColumnIndex!=0)return;
            var grid=(DataGridView)sender;
            string label=Convert.ToString(grid.Rows[e.RowIndex].Cells[0].Value);
            int first=e.RowIndex,last=e.RowIndex;
            while(first>0&&String.Equals(label,Convert.ToString(grid.Rows[first-1].Cells[0].Value),StringComparison.Ordinal))first--;
            while(last+1<grid.Rows.Count&&String.Equals(label,Convert.ToString(grid.Rows[last+1].Cells[0].Value),StringComparison.Ordinal))last++;
            if(first==last)return;
            int visibleStart=grid.FirstDisplayedScrollingRowIndex;
            int visibleCount=grid.DisplayedRowCount(true);
            if(visibleStart<0||visibleCount<1)return;
            int top=Math.Max(first,visibleStart),bottom=Math.Min(last,visibleStart+visibleCount-1);
            if(top>bottom)return;
            Rectangle upper=grid.GetCellDisplayRectangle(0,top,true);
            Rectangle lower=grid.GetCellDisplayRectangle(0,bottom,true);
            var span=new Rectangle(e.CellBounds.Left,upper.Top,e.CellBounds.Width,lower.Bottom-upper.Top);
            using(var background=new SolidBrush(grid.DefaultCellStyle.BackColor.IsEmpty?Color.White:grid.DefaultCellStyle.BackColor))
                e.Graphics.FillRectangle(background,e.CellBounds);
            using(var line=new Pen(grid.GridColor)) {
                int left=e.CellBounds.Left,right=e.CellBounds.Right-1;
                e.Graphics.DrawLine(line,left,e.CellBounds.Top,left,e.CellBounds.Bottom);
                e.Graphics.DrawLine(line,right,e.CellBounds.Top,right,e.CellBounds.Bottom);
                if(e.RowIndex==first)e.Graphics.DrawLine(line,left,e.CellBounds.Top,right,e.CellBounds.Top);
                if(e.RowIndex==last)e.Graphics.DrawLine(line,left,e.CellBounds.Bottom-1,right,e.CellBounds.Bottom-1);
            }
            var clip=e.Graphics.Save();e.Graphics.SetClip(e.CellBounds);
            span.Inflate(-6,0);
            TextRenderer.DrawText(e.Graphics,label,e.CellStyle.Font??grid.Font,span,e.CellStyle.ForeColor,
                TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.WordBreak|
                TextFormatFlags.PreserveGraphicsClipping|TextFormatFlags.NoPrefix);
            e.Graphics.Restore(clip);e.Handled=true;
        }
        static void Add(DataGridView grid,string item,object target,params string[] properties) {
            foreach(string property in properties) {
                var info=target.GetType().GetProperty(property);
                if(info==null)throw new ArgumentException(PluginLanguage.Text("未知参数：","Unknown parameter: ")+property);
                int row=grid.Rows.Add(item,Title(property),info.GetValue(target,null));
                grid.Rows[row].Tag=new Entry{Target=target,Property=info};
            }
        }
        void BuildTables(TwoStageSpec spec) {
            var axes=Page(PluginLanguage.Text("三轴位置","Shaft positions"));
            foreach(var shaft in spec.shafts)Add(axes,ShaftName(shaft.name),shaft,"center_x","origin_y","axis_direction");
            foreach(var shaft in spec.shafts) {
                var sections=Page(ShaftName(shaft.name)+PluginLanguage.Text("轴段"," segments"));
                for(int i=0;i<shaft.sections.Length;i++)Add(sections,PluginLanguage.Text("第 ","Segment ")+(i+1)+PluginLanguage.Text(" 段（"," (")+(shaft.sections[i].kind=="gear"?PluginLanguage.Text("整体齿轮","integral pinion"):PluginLanguage.Text("圆柱","cylinder"))+"）",
                    shaft.sections[i],"diameter","length");
            }
            var keys=Page(PluginLanguage.Text("键槽","Keyways"));
            foreach(var shaft in spec.shafts)for(int i=0;i<shaft.keyways.Length;i++)
                Add(keys,ShaftName(shaft.name)+PluginLanguage.Text("键槽 "," keyway ")+(i+1),shaft.keyways[i],"start","length","width","depth","diameter");
            string[] pairFields={"module","pressure_angle","helix_angle","pinion_teeth","wheel_teeth","pinion_width","wheel_width",
                "pinion_start_y","wheel_start_y","pinion_bore","wheel_bore","pinion_key_width","wheel_key_width",
                "pinion_key_depth","wheel_key_depth","pinion_phase_deg","wheel_phase_deg"};
            Add(Page(PluginLanguage.Text("高速级齿轮副","High-stage gear pair")),PluginLanguage.Text("高速级","High stage"),spec.high_pair,pairFields);
            Add(Page(PluginLanguage.Text("低速级齿轮副","Low-stage gear pair")),PluginLanguage.Text("低速级","Low stage"),spec.low_pair,pairFields);
            var bearings=Page(PluginLanguage.Text("轴承","Bearings"));foreach(var bearing in spec.bearings)Add(bearings,ShaftName(bearing.name),bearing,
                "catalog_name","inner_diameter","outer_diameter","width","front_y","rear_y");
            var housing=Page(PluginLanguage.Text("箱体与端盖","Housing and end covers"));Add(housing,PluginLanguage.Text("箱体","Housing"),spec.housing,"x_min","x_max","y_min","y_max","axis_height",
                "upper_height","floor_thickness","roof_thickness","side_wall","front_wall","rear_wall");
            Add(housing,PluginLanguage.Text("端盖","End cover"),spec,"end_cover_thickness");
        }
        Parameters ReadTables() {
            foreach(var grid in grids)grid.EndEdit();
            foreach(var grid in grids)foreach(DataGridViewRow row in grid.Rows) {
                var entry=(Entry)row.Tag;string raw=Convert.ToString(row.Cells[2].Value);
                object value;
                if(entry.Property.PropertyType==typeof(string))value=raw;
                else if(entry.Property.PropertyType==typeof(int)) {
                    int number;if(!Int32.TryParse(raw,NumberStyles.Integer,CultureInfo.CurrentCulture,out number))
                        throw new ArgumentException(row.Cells[1].Value+PluginLanguage.Text("需要整数。"," must be an integer."));value=number;
                } else {
                    double number;if((!Double.TryParse(raw,NumberStyles.Float,CultureInfo.CurrentCulture,out number)&&
                        !Double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out number))||Double.IsNaN(number)||Double.IsInfinity(number))
                        throw new ArgumentException(row.Cells[1].Value+PluginLanguage.Text("需要有效数值。"," must be a valid number."));value=number;
                }
                entry.Property.SetValue(entry.Target,value,null);
            }
            return working;
        }
        void RefreshTables(){foreach(var grid in grids)foreach(DataGridViewRow row in grid.Rows){var entry=(Entry)row.Tag;row.Cells[2].Value=entry.Property.GetValue(entry.Target,null);}}
        static string PrettyJson(string raw) {
            var result=new StringBuilder();int level=0;bool quoted=false,escaped=false;
            foreach(char ch in raw) {
                if(quoted) {
                    result.Append(ch);
                    if(ch=='"'&&!escaped)quoted=false;
                    if(ch=='\\')escaped=!escaped;else escaped=false;
                    continue;
                }
                if(ch=='"'){quoted=true;result.Append(ch);}
                else if(ch=='{'||ch=='['){result.Append(ch);result.AppendLine();level++;result.Append(new string(' ',level*2));}
                else if(ch=='}'||ch==']'){result.AppendLine();level--;result.Append(new string(' ',level*2));result.Append(ch);}
                else if(ch==','){result.Append(ch);result.AppendLine();result.Append(new string(' ',level*2));}
                else if(ch==':'){result.Append(": ");}
                else if(!Char.IsWhiteSpace(ch))result.Append(ch);
            }
            return result.ToString();
        }
        void UpdateSummary(Parameters p){var s=p.two_stage;double high=s.high_pair.module*(s.high_pair.pinion_teeth+s.high_pair.wheel_teeth)/(2*Math.Cos(s.high_pair.helix_angle*Math.PI/180));
            double low=s.low_pair.module*(s.low_pair.pinion_teeth+s.low_pair.wheel_teeth)/(2*Math.Cos(s.low_pair.helix_angle*Math.PI/180));
            double ratio=(double)s.high_pair.wheel_teeth/s.high_pair.pinion_teeth*s.low_pair.wheel_teeth/s.low_pair.pinion_teeth;
            summary.Text=String.Format(PluginLanguage.Text("高速级中心距 {0:0.###} mm   低速级中心距 {1:0.###} mm   总传动比 {2:0.####}   三根轴 / 四个齿轮 / 六个轴承","High-stage center distance {0:0.###} mm    Low-stage center distance {1:0.###} mm    Total ratio {2:0.####}    3 shafts / 4 gears / 6 bearings"),high,low,ratio);}
    }
}
