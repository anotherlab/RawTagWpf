using System.Configuration;
using System.Data;
using System.Windows;
using Velopack;

namespace RawTagWpf
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            // 1. MUST be the very first line in OnStartup.
            // Handles install/update/uninstall hooks and exits if triggered by the installer.
            VelopackApp.Build().Run();

            base.OnStartup(e);
        }
    }

}
