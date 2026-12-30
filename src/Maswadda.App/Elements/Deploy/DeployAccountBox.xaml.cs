using System.Windows.Controls;

namespace Maswadda.App.Elements;

/// <summary>Whom a pool runs as. The password is only in its box: it is read once, for one use.</summary>
public partial class DeployAccountBox : UserControl
{
    public DeployAccountBox() => InitializeComponent();

    /// <summary>Reads the password and empties the box.</summary>
    public string Take()
    {
        string password = Secret.Password;
        Secret.Clear();
        return password;
    }

    public void Clear() => Secret.Clear();
}
