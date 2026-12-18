using System.Drawing;
using System.Windows.Forms;

namespace AudioLan;

// Cambia el nombre con el que se ve una PC. Lo guarda esa PC, así que se ve igual en todas las PCs y celulares vinculados.
public class RenameForm : Form
{
    public string Result = "";      // vacío = volver al nombre real

    public RenameForm(string host, string? current)
    {
        Icon = AppIcon.Window; Text = "Cambiar nombre";
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(400, 214);
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.F(9.5f);

        var title = Theme.Lbl("Nombre de esta PC", Theme.F(13, FontStyle.Bold), Theme.Text, Theme.Bg, 20, 16, 360, 26);
        var info = Theme.Lbl($"Se verá igual en todas las PCs y celulares vinculados. Su nombre real sigue siendo «{host}».", Theme.F(9), Theme.Muted, Theme.Bg, 20, 46, 360, 36);
        var field = new Field(host, 360) { Left = 20, Top = 90 };
        field.Box.MaxLength = Aliases.MaxLength; field.Box.Text = current ?? "";
        var save = new TextButton("Guardar", 104, true) { Left = 276, Top = 150 };
        var reset = new TextButton("Restablecer", 112) { Left = 20, Top = 150, Visible = !string.IsNullOrEmpty(current) };
        void doSave() { Result = field.Box.Text.Trim(); DialogResult = DialogResult.OK; }
        save.Click += (_, _) => doSave();
        reset.Click += (_, _) => { Result = ""; DialogResult = DialogResult.OK; };
        field.Box.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; doSave(); } };
        Controls.AddRange(new Control[] { title, info, field, reset, save });
        Shown += (_, _) => { field.Box.Focus(); field.Box.SelectAll(); };
    }
}
