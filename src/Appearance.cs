using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VideoDownloader
{
    internal sealed partial class MainWindow
    {
        private static readonly Color Background = Color.FromArgb(16, 23, 26);
        private static readonly Color Surface = Color.FromArgb(24, 34, 38);
        private static readonly Color Field = Color.FromArgb(17, 26, 29);
        private static readonly Color Border = Color.FromArgb(48, 65, 69);
        private static readonly Color TextColor = Color.FromArgb(237, 245, 244);
        private static readonly Color MutedColor = Color.FromArgb(158, 179, 179);
        private readonly Color foreground = TextColor;
        private readonly Color muted = MutedColor;
        private readonly Color accent = Color.FromArgb(111, 225, 197);

        internal MainWindow()
        {
            Text = "VideoDownloader";
            Font = new Font("Segoe UI", 10);
            BackColor = Background;
            ForeColor = foreground;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(870, 620);
            MinimumSize = new Size(712, 650);

            var layout = Grid(new Padding(28, 21, 28, 17), 68, 11, 176, 12, 105, 12, 42, 12, 105, 38);
            layout.GrowStyle = TableLayoutPanelGrowStyle.FixedSize;
            Controls.Add(layout);

            var hero = Grid(Padding.Empty, 35, 25);
            hero.ColumnStyles[0] = new ColumnStyle(SizeType.Absolute, 65);
            hero.ColumnCount = 2;
            hero.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var mark = new DownloadMark { Size = new Size(49, 49), Anchor = AnchorStyles.Left, Margin = Padding.Empty };
            hero.Controls.Add(mark, 0, 0);
            hero.SetRowSpan(mark, 2);
            hero.Controls.Add(Caption("VideoDownloader", foreground, 24, FontStyle.Bold), 1, 0);
            hero.Controls.Add(Caption("Video bağlantılarını MKV olarak kaydet.", muted, 10), 1, 1);
            layout.Controls.Add(hero, 0, 0);

            var source = Section(27, 23, 38, 25, 38);
            source.Controls.Add(Caption("Video kaynağı", foreground, 13, FontStyle.Bold), 0, 0);
            source.Controls.Add(Caption("Video adresi", muted, 9), 0, 1);
            start = ButtonFor("Tarayıcıda Aç", false, async () => await Start());
            source.Controls.Add(Row(TextField(url, "Video adresi"), start, 164), 0, 2);
            url.TextChanged += (sender, args) =>
            {
                start.Text = YouTube.IsSite(url.Text.Trim()) ? "YouTube Hazırla" : "Tarayıcıda Aç";
                if (youtubeAddress != null)
                {
                    youtubeAddress = null;
                    choices.Items.Clear();
                    choices.Invalidate();
                    counts.Text = "";
                    UpdateButtons();
                }
            };

            source.Controls.Add(Caption("Bulunan kaynaklar", muted, 9), 0, 3);
            choices.AccessibleName = "Bulunan kaynaklar";
            choices.DropDownStyle = ComboBoxStyle.DropDownList;
            choices.DrawMode = DrawMode.OwnerDrawFixed;
            choices.ItemHeight = 23;
            choices.DropDownHeight = 220;
            choices.FlatStyle = FlatStyle.Flat;
            choices.BackColor = Field;
            choices.ForeColor = foreground;
            choices.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            choices.Margin = Padding.Empty;
            choices.DrawItem += DrawSource;
            scan = ButtonFor("Kaynakları Tara", false, async () => await Scan());
            source.Controls.Add(Row(FieldFrame(choices, 8), scan, 164), 0, 4);
            layout.Controls.Add(source, 0, 2);

            var save = Section(26, 21, 37);
            save.ColumnCount = 2;
            save.ColumnStyles[0] = new ColumnStyle(SizeType.Percent, 63);
            save.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37));
            var saveHeading = Caption("Kayıt ayarları", foreground, 13, FontStyle.Bold);
            save.Controls.Add(saveHeading, 0, 0);
            save.SetColumnSpan(saveHeading, 2);
            save.Controls.Add(Caption("Kayıt klasörü", muted, 9), 0, 1);
            var nameCaption = Caption("Dosya adı", muted, 9);
            nameCaption.Margin = new Padding(14, 0, 0, 0);
            save.Controls.Add(nameCaption, 1, 1);
            var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            output.Text = Directory.Exists(downloads) ? downloads : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            outputBrowse = ButtonFor("Gözat...", false, ChooseOutput);
            outputBrowse.AccessibleName = "Kayıt klasörüne gözat";
            save.Controls.Add(Row(TextField(output, "Kayıt klasörü"), outputBrowse, 97), 0, 2);
            title.Text = "Video";
            var nameField = TextField(title, "Dosya adı");
            nameField.Margin = new Padding(14, 0, 0, 0);
            save.Controls.Add(nameField, 1, 2);
            layout.Controls.Add(save, 0, 4);

            download = ButtonFor("Videoyu İndir", true, async () => await Download());
            cancel = ButtonFor("İptal", false, () => { if (operation != null) operation.Cancel(); else StopCapture(); });
            var actions = Grid(Padding.Empty, 42);
            actions.ColumnCount = 3;
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 155));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 181));
            cancel.Margin = new Padding(0, 0, 10, 0);
            actions.Controls.Add(cancel, 1, 0);
            actions.Controls.Add(download, 2, 0);
            layout.Controls.Add(actions, 0, 6);

            var activity = Section(20, 42, 15, 7);
            activity.Controls.Add(Caption("Durum", muted, 9, FontStyle.Bold), 0, 0);
            ConfigureLabel(status, "Video adresini yapıştırarak başla.", foreground, 10);
            status.AutoEllipsis = false;
            activity.Controls.Add(status, 0, 1);
            ConfigureLabel(counts, "", muted, 8.5f);
            activity.Controls.Add(counts, 0, 2);
            progress.Dock = DockStyle.Fill;
            progress.Margin = Padding.Empty;
            progress.AccessibleName = "İndirme ilerlemesi";
            activity.Controls.Add(progress, 0, 3);
            layout.Controls.Add(activity, 0, 8);

            ConfigureLabel(toolsStatus, "", muted, 9);
            toolsBrowse = ButtonFor("FFmpeg Klasörü", false, ChooseTools);
            var footer = Row(toolsStatus, toolsBrowse, 144);
            footer.Padding = new Padding(0, 6, 0, 0);
            layout.Controls.Add(footer, 0, 9);

            choices.SelectedIndexChanged += (sender, args) => { choices.Invalidate(); UpdateButtons(); };
            ffmpegFolder = MediaTools.Find();
            UpdateTools();
            UpdateButtons();
            AcceptButton = start;
            ActiveControl = url;
        }

        private static TableLayoutPanel Grid(Padding padding, params int[] heights)
        {
            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = padding,
                ColumnCount = 1, RowCount = heights.Length + 1
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in heights) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            return grid;
        }

        private static TableLayoutPanel Section(params int[] heights)
        {
            var panel = Grid(new Padding(15, 10, 15, 10), heights);
            panel.BackColor = Surface;
            panel.Paint += (sender, args) =>
                ControlPaint.DrawBorder(args.Graphics, panel.ClientRectangle, Border, ButtonBorderStyle.Solid);
            return panel;
        }

        private Label Caption(string text, Color color, float size, FontStyle style = FontStyle.Regular)
        {
            var label = new Label();
            ConfigureLabel(label, text, color, size, style);
            return label;
        }

        private void ConfigureLabel(Label label, string text, Color color, float size, FontStyle style = FontStyle.Regular)
        {
            label.Text = text;
            label.Font = new Font(Font.FontFamily, size, style);
            label.ForeColor = color;
            label.Dock = DockStyle.Fill;
            label.Margin = Padding.Empty;
            label.AutoEllipsis = true;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.UseMnemonic = false;
        }

        private Control TextField(TextBox field, string name)
        {
            field.AccessibleName = name;
            field.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            field.BackColor = Field;
            field.ForeColor = foreground;
            field.BorderStyle = BorderStyle.None;
            field.Margin = Padding.Empty;
            return FieldFrame(field, 11);
        }

        private Control FieldFrame(Control field, int inset)
        {
            var frame = Grid(new Padding(inset, 0, inset, 0));
            frame.BackColor = Field;
            frame.Controls.Add(field, 0, 0);
            frame.Paint += (sender, args) =>
                ControlPaint.DrawBorder(args.Graphics, frame.ClientRectangle, field.Focused ? accent : Border, ButtonBorderStyle.Solid);
            field.Enter += (sender, args) => frame.Invalidate();
            field.Leave += (sender, args) => frame.Invalidate();
            return frame;
        }

        private Button ButtonFor(string caption, bool primary, Action action)
        {
            var button = new ThemeButton
            {
                Text = caption, Dock = DockStyle.Fill, Margin = Padding.Empty, FlatStyle = FlatStyle.Flat,
                BackColor = primary ? accent : Color.FromArgb(32, 46, 50),
                ForeColor = primary ? Background : foreground,
                Font = new Font(Font.FontFamily, 9.5f, FontStyle.Bold),
                Cursor = Cursors.Hand, UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = primary ? accent : Border;
            button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(144, 237, 215) : Color.FromArgb(45, 64, 68);
            button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(83, 198, 170) : Color.FromArgb(37, 54, 58);
            button.Click += (sender, args) => action();
            button.EnabledChanged += (sender, args) =>
            {
                button.BackColor = button.Enabled && primary ? accent : Color.FromArgb(32, 46, 50);
                button.FlatAppearance.BorderColor = button.Enabled && primary ? accent : Border;
            };
            return button;
        }

        private static Control Row(Control first, Control second, int width)
        {
            var row = Grid(Padding.Empty);
            row.ColumnCount = 2;
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
            second.Margin = new Padding(8, 0, 0, 0);
            row.Controls.Add(first, 0, 0);
            row.Controls.Add(second, 1, 0);
            return row;
        }

        private void DrawSource(object sender, DrawItemEventArgs args)
        {
            bool selected = (args.State & DrawItemState.Selected) != 0;
            using (var brush = new SolidBrush(selected ? Color.FromArgb(35, 80, 73) : Field))
                args.Graphics.FillRectangle(brush, args.Bounds);
            string text = args.Index >= 0 ? choices.GetItemText(choices.Items[args.Index]) : "";
            if (args.Index < 0 && choices.Items.Count == 0) text = "Henüz kaynak seçilmedi";
            var bounds = Rectangle.Inflate(args.Bounds, -4, 0);
            TextRenderer.DrawText(args.Graphics, text, choices.Font, bounds, args.Index < 0 ? muted : foreground,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            args.DrawFocusRectangle();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = 1;
            if (DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)) != 0)
                DwmSetWindowAttribute(Handle, 19, ref dark, sizeof(int));
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        private sealed class ThemeButton : Button
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                if (Enabled)
                {
                    base.OnPaint(e);
                    return;
                }

                e.Graphics.Clear(BackColor);
                ControlPaint.DrawBorder(e.Graphics, ClientRectangle, Border, ButtonBorderStyle.Solid);
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Color.FromArgb(126, 149, 149),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
        }

        private sealed class SourcePicker : ComboBox
        {
            protected override void WndProc(ref Message message)
            {
                const int paint = 0x000F;
                const int print = 0x0317;
                const int printClient = 0x0318;
                base.WndProc(ref message);
                if (message.Msg == paint)
                {
                    using (var graphics = CreateGraphics()) PaintSelection(graphics);
                }
                else if ((message.Msg == print || message.Msg == printClient) && message.WParam != IntPtr.Zero)
                {
                    using (var graphics = Graphics.FromHdc(message.WParam)) PaintSelection(graphics);
                }
            }

            private void PaintSelection(Graphics graphics)
            {
                using (var fill = new SolidBrush(Field)) graphics.FillRectangle(fill, ClientRectangle);
                string text = SelectedIndex >= 0 ? GetItemText(SelectedItem) : "Henüz kaynak seçilmedi";
                var bounds = new Rectangle(4, 0, Math.Max(0, Width - 28), Height);
                TextRenderer.DrawText(graphics, text, Font, bounds, SelectedIndex >= 0 ? TextColor : MutedColor,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                int x = Width - 12;
                int y = Height / 2;
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var stroke = new Pen(MutedColor, 1.5f))
                    graphics.DrawLines(stroke, new[] { new Point(x - 4, y - 2), new Point(x, y + 2), new Point(x + 4, y - 2) });
            }
        }

        private sealed class DownloadProgress : ProgressBar
        {
            internal DownloadProgress()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            }

            public new int Value
            {
                get { return base.Value; }
                set { base.Value = value; Invalidate(); }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                using (var track = new SolidBrush(Border)) e.Graphics.FillRectangle(track, ClientRectangle);
                int width = ClientSize.Width * Value / Maximum;
                using (var fill = new SolidBrush(Color.FromArgb(111, 225, 197)))
                    e.Graphics.FillRectangle(fill, 0, 0, width, ClientSize.Height);
            }
        }

        private sealed class DownloadMark : Control
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.ScaleTransform(Width / 48f, Height / 48f);
                using (var tile = new SolidBrush(Color.FromArgb(28, 62, 57)))
                    e.Graphics.FillRectangle(tile, 0, 0, 48, 48);
                using (var stroke = new Pen(Color.FromArgb(111, 225, 197), 2.5f))
                {
                    stroke.StartCap = LineCap.Round;
                    stroke.EndCap = LineCap.Round;
                    stroke.LineJoin = LineJoin.Round;
                    e.Graphics.DrawLine(stroke, 24, 13, 24, 27);
                    e.Graphics.DrawLines(stroke, new[] { new Point(18, 22), new Point(24, 28), new Point(30, 22) });
                    e.Graphics.DrawLines(stroke, new[] { new Point(14, 29), new Point(14, 35), new Point(34, 35), new Point(34, 29) });
                }
            }
        }
    }
}
