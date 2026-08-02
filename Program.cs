namespace X670E_E;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();

        if (!SystemInfoReader.IsSupportedBoard(out var detected))
        {
            MessageBox.Show(
                "This tool only supports the ASUS ROG STRIX X670E-E Gaming WiFi.\n\n" +
                $"Detected motherboard:\n{detected}\n\n" +
                "M.2 lane layout, DIMM silkscreen mapping, and bandwidth rules are board-specific.",
                "Unsupported motherboard",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return;
        }

        Application.Run(new MainForm());
    }
}
