using System;
using System.Drawing;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Microsoft.VisualBasic.FileIO;

internal static class Theme {
    public static readonly Color Ink = Color.FromArgb(25,43,50);
    public static readonly Color Teal = Color.FromArgb(12,110,98);
    public static readonly Color Paper = Color.FromArgb(246,248,247);
    public static Button Button(string text, bool primary) {
        var b = new Button {Text=text, AutoSize=true, Height=36, FlatStyle=FlatStyle.Flat,
            Cursor=Cursors.Hand, BackColor=primary?Teal:Color.White, ForeColor=primary?Color.White:Ink,
            Padding=new Padding(10,3,10,3), UseVisualStyleBackColor=false};
        b.FlatAppearance.BorderSize=primary?0:1;
        b.FlatAppearance.BorderColor=Color.FromArgb(213,222,218);
        return b;
    }
}

internal sealed class Workspace : Form {
    readonly DataGridView grid = new DataGridView();
    readonly Label title = new Label(), meta = new Label(), position = new Label();
    readonly Panel empty = new Panel();
    readonly Button prev=Theme.Button("上一页",false), next=Theme.Button("下一页",false);
    readonly List<string[]> rows = new List<string[]>();
    TextFieldParser reader;
    int page;
    const int PageSize=100;

    public Workspace() {
        Icon=AppBrand.Icon;
        Text="IoTDB Viewer"; Font=new Font("Microsoft YaHei UI",10); ForeColor=Theme.Ink;
        ClientSize=new Size(1060,670); MinimumSize=new Size(820,520); StartPosition=FormStartPosition.CenterScreen;
        var rail=new Panel {Dock=DockStyle.Left, Width=200, BackColor=Theme.Ink, Padding=new Padding(18,28,18,18)};
        var brand=new Label {Text="IoTDB  Viewer", ForeColor=Color.White, Dock=DockStyle.Top, Height=66, Font=new Font("Segoe UI Semibold",20)};
        var data=Nav("▦    数据浏览",true);
        var connections=Nav("☷    连接管理",false);
        connections.Click+=delegate { using(var dialog=new Viewer()){dialog.StartPosition=FormStartPosition.CenterParent; dialog.ShowDialog(this);} };
        data.Click+=delegate {grid.Focus();};
        rail.Controls.Add(connections); rail.Controls.Add(data); rail.Controls.Add(brand);
        var main=new Panel {Dock=DockStyle.Fill, Padding=new Padding(26), BackColor=Theme.Paper};
        var header=new Panel {Dock=DockStyle.Top, Height=86};
        var open=Theme.Button("打开数据文件",true); open.Dock=DockStyle.Right;
        var actions=new Panel {Dock=DockStyle.Right, Width=135,Padding=new Padding(0,9,0,35)};
        actions.Controls.Add(open); open.Click+=delegate {Choose();};
        title.Text="数据浏览"; title.Font=new Font(Font.FontFamily,21,FontStyle.Bold); title.Dock=DockStyle.Top; title.Height=48; title.AutoEllipsis=true;
        meta.Text="本地导出文件"; meta.Dock=DockStyle.Fill; meta.ForeColor=Color.FromArgb(88,109,109); meta.AutoEllipsis=true;
        var heading=new Panel {Dock=DockStyle.Fill}; heading.Controls.Add(meta); heading.Controls.Add(title);
        header.Controls.Add(heading); header.Controls.Add(actions);
        var foot=new Panel {Dock=DockStyle.Bottom,Height=56,Padding=new Padding(0,12,0,0)};
        var pager=new FlowLayoutPanel {Dock=DockStyle.Right,Width=210,FlowDirection=FlowDirection.RightToLeft};
        pager.Controls.Add(next); pager.Controls.Add(prev); prev.Enabled=next.Enabled=false;
        position.Text="尚未打开文件"; position.Dock=DockStyle.Fill; position.TextAlign=ContentAlignment.MiddleLeft;
        foot.Controls.Add(position); foot.Controls.Add(pager);
        prev.Click+=delegate {if(page>0){page--; Render();}};
        next.Click+=delegate {if(next.Enabled){page++; Render();}};
        grid.Dock=DockStyle.Fill; grid.ReadOnly=true; grid.AllowUserToAddRows=false; grid.AllowUserToDeleteRows=false;
        grid.RowHeadersVisible=false; grid.EnableHeadersVisualStyles=false; grid.BackgroundColor=Color.White; grid.BorderStyle=BorderStyle.None;
        grid.GridColor=Color.FromArgb(223,232,229); grid.CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal;
        grid.ColumnHeadersDefaultCellStyle.BackColor=Color.FromArgb(224,237,232); grid.ColumnHeadersDefaultCellStyle.ForeColor=Theme.Ink;
        grid.DefaultCellStyle.SelectionBackColor=Color.FromArgb(191,228,217); grid.DefaultCellStyle.SelectionForeColor=Theme.Ink;
        grid.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(248,250,249); grid.RowTemplate.Height=33;
        grid.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing; grid.ColumnHeadersHeight=40;
        empty.Dock=DockStyle.Fill; empty.BackColor=Color.White; empty.Paint+=PaintEmpty;
        var content=new Panel {Dock=DockStyle.Fill}; content.Controls.Add(grid); content.Controls.Add(empty); empty.BringToFront();
        main.Controls.Add(content); main.Controls.Add(foot); main.Controls.Add(header); Controls.Add(main); Controls.Add(rail);
        AllowDrop=true;
        DragEnter+=delegate(object s,DragEventArgs e){if(e.Data.GetDataPresent(DataFormats.FileDrop))e.Effect=DragDropEffects.Copy;};
        DragDrop+=delegate(object s,DragEventArgs e){var files=(string[])e.Data.GetData(DataFormats.FileDrop); if(files!=null && files.Length==1) OpenFile(files[0]);};
        FormClosed+=delegate {if(reader!=null)reader.Dispose();};
    }
    static Button Nav(string text,bool active){
        var b=Theme.Button(text,true); b.Dock=DockStyle.Top; b.Height=48; b.AutoSize=false;
        b.BackColor=active?Theme.Teal:Theme.Ink; b.TextAlign=ContentAlignment.MiddleLeft; return b;
    }
    void PaintEmpty(object sender,PaintEventArgs e){
        var g=e.Graphics; g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        int x=empty.Width/2,y=empty.Height/2-38;
        using(var pale=new SolidBrush(Color.FromArgb(231,244,238)))g.FillEllipse(pale,x-40,y-40,80,80);
        using(var pen=new Pen(Theme.Teal,2)){
            g.DrawRectangle(pen,x-19,y-14,38,28); g.DrawLine(pen,x-19,y-4,x+19,y-4);
            g.DrawLine(pen,x-19,y+5,x+19,y+5); g.DrawLine(pen,x-6,y-4,x-6,y+14);
        }
        using(var bold=new Font(Font.FontFamily,15,FontStyle.Bold))
            TextRenderer.DrawText(g,"打开一份数据文件",bold,new Rectangle(0,y+54,empty.Width,35),Theme.Ink,TextFormatFlags.HorizontalCenter);
        TextRenderer.DrawText(g,"将 CSV 或 TSV 拖到这里，或点击右上角打开",Font,new Rectangle(0,y+92,empty.Width,32),Color.DimGray,TextFormatFlags.HorizontalCenter);
    }
    void Choose(){using(var d=new OpenFileDialog {Filter="数据文件 (*.csv;*.tsv)|*.csv;*.tsv",Title="打开本地数据文件"}){if(d.ShowDialog(this)==DialogResult.OK)OpenFile(d.FileName);}}
    internal void OpenFile(string path){
        TextFieldParser candidate=null;
        try {
            string ext=Path.GetExtension(path).ToLowerInvariant();
            if(ext!=".csv" && ext!=".tsv")throw new InvalidDataException("请选择 CSV 或 TSV 文件。");
            candidate=new TextFieldParser(path,System.Text.Encoding.UTF8,true);
            candidate.SetDelimiters(ext==".tsv"?"\t":","); candidate.TrimWhiteSpace=false;
            var headers=candidate.ReadFields();
            if(headers==null || headers.Length==0)throw new InvalidDataException("文件缺少表头。");
            if(reader!=null)reader.Dispose(); reader=candidate; candidate=null; page=0; rows.Clear(); grid.Columns.Clear();
            for(int i=0;i<headers.Length;i++){
                var col=new DataGridViewTextBoxColumn {HeaderText=headers[i],Width=Math.Min(440,Math.Max(140,TextRenderer.MeasureText(headers[i],Font).Width+24)),SortMode=DataGridViewColumnSortMode.NotSortable};
                grid.Columns.Add(col);
            }
            title.Text=Path.GetFileName(path); meta.Text=path; empty.Visible=false; Render();
        }catch(Exception ex){MessageBox.Show(this,ex.Message,"读取失败");}
        finally{if(candidate!=null)candidate.Dispose();}
    }
    void Render(){
        int first=page*PageSize;
        try {
            while(reader!=null && rows.Count<first+PageSize+1 && !reader.EndOfData){
                var row=reader.ReadFields();
                if(row.Length!=grid.Columns.Count)throw new InvalidDataException("第 "+(rows.Count+1)+" 条数据与表头列数不符。");
                rows.Add(row);
            }
            if(reader!=null && reader.EndOfData){reader.Dispose();reader=null;}
        }catch(Exception ex){if(reader!=null)reader.Dispose();reader=null;MessageBox.Show(this,ex.Message,"读取中止");}
        grid.Rows.Clear();
        int end=Math.Min(first+PageSize,rows.Count);
        for(int i=first;i<end;i++)grid.Rows.Add(rows[i]);
        prev.Enabled=page>0; next.Enabled=end<rows.Count;
        position.Text=rows.Count==0?"文件只有表头":String.Format("第 {0} 页     ·     第 {1:N0} – {2:N0} 条     ·     {3} 列",page+1,first+1,end,grid.Columns.Count);
    }
}
