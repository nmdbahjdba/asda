// VIctory NVIDIA launcher: start-up, one window at a time.
namespace VictoryLauncher;

static class Program
{
    [STAThread]
    static void Main()
    {
        using var single = new Mutex(true, @"Local\VIctoryNvidiaLauncher", out bool first);
        if (!first)
        {
            MessageBox.Show("The launcher is already open.", "VIctory NVIDIA", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
