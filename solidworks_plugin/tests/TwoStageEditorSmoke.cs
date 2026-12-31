using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using ReducerSW;

class TwoStageEditorSmoke {
    [STAThread] static void Main(string[] args) {
        try {Check(args);}catch(Exception ex){Console.WriteLine(ex.GetType().Name+" "+ex.Message+" "+ex.StackTrace);System.Environment.ExitCode=1;}
    }
    static void Check(string[] args) {
        Application.EnableVisualStyles();
        foreach(bool choose in new[]{true,false})
        using (var form=new TwoStageEditor(Path.Combine(Generator.ProjectRoot(),"parameters_two_stage.json"),choose)) {
            form.StartPosition=FormStartPosition.Manual;
            form.Location=new Point(-20000,-20000);
            form.Show();
            Application.DoEvents();
            var tabs=form.Controls.OfType<TabControl>().Single();
            if(tabs.TabPages.Count!=9||tabs.SelectedIndex!=0)throw new Exception("Unexpected initial page");
            var actions=form.Controls.OfType<FlowLayoutPanel>().Single();
            var option=form.Controls.OfType<CheckBox>().Single();
            if(!option.Checked||!form.AddAssemblyMates)throw new Exception("Expected mates by default");
            option.Checked=false;
            foreach(TabPage page in tabs.TabPages) {
                tabs.SelectedTab=page;
                Application.DoEvents();
                var grid=page.Controls.OfType<DataGridView>().Single();
                if(grid.Rows.Count==0||grid.Columns.Count!=3||!grid.Visible)throw new Exception(page.Text);
                if(!option.Visible||form.AddAssemblyMates||actions.Controls.OfType<Button>().Count(b=>b.Visible)!=5)
                    throw new Exception("Missing controls on "+page.Text);
            }
            tabs.SelectedIndex=0;
            option.Checked=true;
            Application.DoEvents();
            if(choose&&args.Length>0)using(var bitmap=new Bitmap(form.Width,form.Height)) {
                form.DrawToBitmap(bitmap,new Rectangle(0,0,bitmap.Width,bitmap.Height));
                bitmap.Save(args[0],System.Drawing.Imaging.ImageFormat.Png);
            }
            Console.WriteLine("9 parameter tabs / 5 actions / mates option: PASS");
        }
    }
}