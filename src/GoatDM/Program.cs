namespace GoatDM;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var application = new System.Windows.Application
        {
            ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose
        };
        application.Run(new MainWindow(BrowserHandoff.GetUrlArgument(args)));
    }
}
