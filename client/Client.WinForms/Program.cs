namespace Client.WinForms;

static class Program
{
    [STAThread]
    static void Main()
    {
        try
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new MainForm());
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                $"The forum client could not start.\n\n{exception}",
                "Forum Pub/Sub startup error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }
}
