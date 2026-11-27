namespace OrbitToolbox;
internal static class HomeUi
{
    internal static Button Button(string text,Action click,bool primary=false)
    {
        var button=new HomeActionButton {Text=text,Font=Ui.Font(9),Height=36,Width=120,FlatStyle=FlatStyle.Flat,ForeColor=primary?Ui.Bg:Ui.Text,BackColor=primary?Ui.Cyan:Ui.Card,Cursor=Cursors.Hand,Margin=new(0,0,10,0)};
        button.FlatAppearance.BorderColor=Ui.Border;button.FlatAppearance.MouseOverBackColor=primary?Ui.Green:Color.FromArgb(35,48,68);button.Click+=(_,_)=>click();return button;
    }
    sealed class HomeActionButton:Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if(Enabled){base.OnPaint(e);return;}
            e.Graphics.Clear(Ui.Card);using var border=new Pen(Ui.Border);e.Graphics.DrawRectangle(border,0,0,Width-1,Height-1);
            TextRenderer.DrawText(e.Graphics,Text,Font,new Rectangle(5,0,Math.Max(0,Width-10),Height),Ui.Muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
        }
    }
}
