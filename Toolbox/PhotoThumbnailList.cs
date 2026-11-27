using System.ComponentModel;

namespace OrbitToolbox;

// Native ListView retains keyboard selection and scrolling; custom painting keeps
// selected thumbnails readable on the same dark surface as the image preview.
internal sealed class PhotoThumbnailList : ListView
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<ListViewItem, string>? BadgeText { get; set; }
    public PhotoThumbnailList()
    {
        DoubleBuffered = true; OwnerDraw = true; Alignment = ListViewAlignment.Top;
        AutoArrange = true; LabelWrap = true;
    }
    protected override void OnDrawItem(DrawListViewItemEventArgs e)
    {
        if (View != View.LargeIcon) { e.DrawDefault = true; base.OnDrawItem(e); return; }
        var bounds = e.Bounds; if (bounds.Width < 8 || bounds.Height < 8) return;
        var tile = Rectangle.Inflate(bounds, -3, -2);
        using (var bg = new SolidBrush(e.Item.Selected ? Color.FromArgb(27, 52, 68) : BackColor)) e.Graphics.FillRectangle(bg, bounds);
        if (e.Item.Selected) { using var edge = new Pen(Ui.Cyan); e.Graphics.DrawRectangle(edge, tile.X, tile.Y, tile.Width - 1, tile.Height - 1); }
        if (LargeImageList is { } images && e.Item.ImageIndex >= 0 && e.Item.ImageIndex < images.Images.Count)
        {
            var size = images.ImageSize;
            int x = bounds.X + (bounds.Width - size.Width) / 2, y = bounds.Y + 4;
            images.Draw(e.Graphics, x, y, e.Item.ImageIndex);
            string badge = BadgeText?.Invoke(e.Item) ?? "";
            if (badge.Length > 0)
            {
                using var font = Ui.Font(8);
                Size measured = TextRenderer.MeasureText(badge, font);
                var badgeBounds = new Rectangle(x + 5, y + 5, Math.Min(size.Width - 10, measured.Width + 8), measured.Height + 3);
                using var shade = new SolidBrush(Color.FromArgb(225, Ui.Side)); e.Graphics.FillRectangle(shade, badgeBounds);
                TextRenderer.DrawText(e.Graphics, badge, font, badgeBounds, Ui.Amber, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
            var caption = new Rectangle(bounds.X + 7, y + size.Height + 1, bounds.Width - 14, Math.Max(18, bounds.Bottom - y - size.Height - 3));
            TextRenderer.DrawText(e.Graphics, e.Item.Text, Font, caption, e.Item.Selected ? Color.White : Ui.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
        base.OnDrawItem(e);
    }
    protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e) { e.DrawDefault = true; base.OnDrawSubItem(e); }
    protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e) { e.DrawDefault = true; base.OnDrawColumnHeader(e); }
}
