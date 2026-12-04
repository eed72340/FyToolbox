namespace FyManager;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        CrashLog.Install();

#if DEBUG
        // 开发期自检钩子，Release 构建里不存在，避免暴露到用户入口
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
#endif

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
