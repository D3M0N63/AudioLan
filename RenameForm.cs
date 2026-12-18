using System.Drawing;
using System.Windows.Forms;

namespace AudioLan;

// Cambia cómo se llama una PC solo dentro de esta app (el nombre real no cambia).
public class RenameForm : Form
{
    public RenameForm(string host)
    {
        Icon = AppIcon.Window; Text = "Cambiar nombre";
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(400, 214);
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.F(9.5f);

        var title = Theme.Lbl("Nombre de esta PC en la app", Theme.F(13, FontStyle.Bold), Theme.Text, Theme.Bg, 20, 16, 360, 26);
        var info = Theme.Lbl($"Solo cambia cómo la ves aquí. Su nombre real sigue siendo «{host}».", Theme.F(9), Theme.Muted, Theme.Bg, 20, 46, 360, 36);
        var field = new Field(host, 360) { Left = 20, Top = 90 };
        field.Box.MaxLength = Aliases.MaxLength;
        field.Box.Text = Aliases.Has(host) ? Aliases.Display(host) : "";
        var save = new TextButton("Guardar", 104, true) { Left = 276, Top = 150 };
        var reset = new TextButton("Restablecer", 112) { Left = 20, Top = 150, Visible = Aliases.Has(host) };
        void doSave() { Aliases.Set(host, field.Box.Text); DialogResult = DialogResult.OK; }
        save.Click += (_, _) => doSave();
        reset.Click += (_, _) => { Aliases.Set(host, null); DialogResult = DialogResult.OK; };
        field.Box.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; doSave(); } };
        Controls.AddRange(new Control[] { title, info, field, reset, save });
        Shown += (_, _) => { field.Box.Focus(); field.Box.SelectAll(); };
    }
}
