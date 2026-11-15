namespace FyManager;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        if (args.Length >= 3 && args[0] == "--arsc-test")
        {
            string msg;
            try
            {
                var form = new ArscEditorForm(args[1]);
                msg = form.SelfTest();
                form.Dispose();
            }
            catch (Exception ex) { msg = "ERR 构造: " + ex.Message; }
            File.WriteAllText(args[2], msg);
            return;
        }

        string startDir = null;
        string startFile = null;
        if (args.Length > 0 && !string.IsNullOrWhiteSpace(args[0]))
        {
            try
            {
                string arg = Path.GetFullPath(args[0].Trim().Trim('"'));
                if (Directory.Exists(arg)) startDir = arg;
                else if (File.Exists(arg))
                {
                    startFile = arg;
                    startDir = Path.GetDirectoryName(arg);
                }
            }
            catch { }
        }

        if (string.IsNullOrEmpty(startDir))
            startDir = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);

        Application.Run(new MainForm(startDir, startFile));
    }
}
