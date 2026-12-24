namespace DupleXMail;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(args is ["--shots", var dir] ? dir : null));
    }
}
