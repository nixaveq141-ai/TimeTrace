using System.Drawing;
using Forms = System.Windows.Forms;

namespace TimeTrace.Desktop;

internal sealed class TrayColors : Forms.ProfessionalColorTable
{
    private static readonly Color Surface = Color.White;
    private static readonly Color Selected = Color.FromArgb(229, 241, 238);
    private static readonly Color Border = Color.FromArgb(207, 219, 216);
    private static readonly Color ActiveBorder = Color.FromArgb(123, 145, 141);

    public override Color ToolStripDropDownBackground => Surface;
    public override Color MenuBorder => Border;
    public override Color MenuItemBorder => ActiveBorder;
    public override Color MenuItemSelected => Selected;
    public override Color SeparatorDark => Border;
    public override Color SeparatorLight => Surface;
}
