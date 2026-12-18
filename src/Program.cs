using System;
using System.Windows.Forms;

namespace RarEritici
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Lang.Load();
            Theme.Load();
            Application.Run(new MainForm(args.Length > 0 ? args[0] : null));
        }
    }
}
