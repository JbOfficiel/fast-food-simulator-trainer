namespace Launcher;

internal sealed class LauncherWindow : Form
{
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 30 * 60 * 1000 };
    private readonly CancellationTokenSource lifetime = new();
    private readonly Label status;
    private readonly Button check;
    private readonly bool testRun;
    private bool checking;

    internal LauncherWindow(Guid? readyId, bool skipStartupCheck, bool testRun)
    {
        this.testRun = testRun;
        Text = "Fast Food Trainer";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(620, 280);
        MinimumSize = new Size(500, 300);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.FromArgb(21, 25, 30);
        ForeColor = Color.FromArgb(243, 244, 246);
        Font = new Font("Segoe UI", 10f);
        if (testRun)
            ShowInTaskbar = false;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(28), ColumnCount = 1, RowCount = 4
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        Controls.Add(layout);

        layout.Controls.Add(new Label
        {
            Text = Text, Font = new Font("Segoe UI Semibold", 24f), Dock = DockStyle.Fill
        });
        layout.Controls.Add(new Label
        {
            Text = $"Version {ReleaseFeed.Installed}", ForeColor = Color.FromArgb(178, 191, 207), AutoSize = true
        });
        status = new Label
        {
            Text = "Le canal de mise à jour GitHub reste à configurer.", Dock = DockStyle.Fill,
            Padding = new Padding(0, 8, 0, 0)
        };
        layout.Controls.Add(status);
        check = new Button
        {
            Text = "Vérifier les mises à jour", AutoSize = true, Padding = new Padding(10, 0, 10, 0),
            FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(44, 71, 94), Enabled = ReleaseFeed.Configured
        };
        check.FlatAppearance.BorderSize = 0;
        layout.Controls.Add(check);
        check.Click += async (_, _) => await CheckAsync();
        timer.Tick += async (_, _) => await CheckAsync();
        FormClosed += (_, _) => { timer.Stop(); lifetime.Cancel(); };
        Shown += async (_, _) =>
        {
            UpdateInstaller.Log(UpdateInstaller.DirectoryPath, $"Launcher démarré {ReleaseFeed.Installed}.");
            if (readyId is Guid id)
                UpdateInstaller.ConfirmLaunch(id);
            if (!ReleaseFeed.Configured)
                return;
            if (skipStartupCheck)
                status.Text = "Recherche automatique différée après la restauration.";
            timer.Start();
            if (!skipStartupCheck)
                await CheckAsync();
            if (this.testRun && !IsDisposed)
                Close();
        };
    }

    private async Task CheckAsync()
    {
        if (checking)
            return;
        checking = true;
        check.Enabled = false;
        try
        {
            status.Text = "Recherche d’une nouvelle version…";
            using var feed = new ReleaseFeed();
            var release = await feed.LatestAsync(lifetime.Token);
            if (release is null)
            {
                SetStatus("Aucune version plus récente disponible.");
                return;
            }

            status.Text = $"Téléchargement et vérification de la version {release.Version}…";
            await UpdateInstaller.PrepareAsync(feed, release, testRun, lifetime.Token);
            SetStatus($"Redémarrage pour installer la version {release.Version}.");
            Close();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            SetStatus($"Mise à jour indisponible. {ex.Message}");
        }
        finally
        {
            checking = false;
            if (!IsDisposed)
                check.Enabled = true;
        }
    }

    private void SetStatus(string message)
    {
        if (!IsDisposed)
            status.Text = message;
        UpdateInstaller.Log(UpdateInstaller.DirectoryPath, message);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            timer.Dispose();
        base.Dispose(disposing);
    }
}
