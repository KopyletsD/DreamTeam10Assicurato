using Client.Core;

namespace Client.WinForms;

public class MainForm : Form
{
    readonly ChatClient _client = new();
    readonly System.Windows.Forms.Timer _ping = new() { Interval = 30000 }; 
    readonly TextBox _host = new() { Text = "localhost", Width = 120 };
    readonly NumericUpDown _port = new() { Minimum = 1, Maximum = 65535, Value = 5000, Width = 70 };
    readonly TextBox _user = new() { PlaceholderText = "username", Width = 120 };
    readonly Button _connect = new() { Text = "Connect", AutoSize = true };
    readonly ListBox _log = new() { Dock = DockStyle.Fill };
    readonly TextBox _input = new() { Dock = DockStyle.Fill, Enabled = false };
    readonly Button _send = new() { Text = "Send", AutoSize = true, Enabled = false };
    readonly Label _status = new() { Text = "Disconnected. Start the tunnel first.", AutoSize = true };

    public MainForm()
    {
        Text = "Client";
        Size = new Size(640, 480);
        MinimumSize = new Size(480, 320);

        var top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
        top.Controls.AddRange(new Control[] { _host, _port, _user, _connect });

        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1 };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(_input, 0, 0);
        bottom.Controls.Add(_send, 1, 0);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(8) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(top, 0, 0);
        root.Controls.Add(_log, 0, 1);
        root.Controls.Add(bottom, 0, 2);
        root.Controls.Add(_status, 0, 3);
        Controls.Add(root);

        _connect.Click += OnConnectClick;
        _send.Click += async (_, _) => await SendInputAsync();
        _input.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            await SendInputAsync();
        };

        // These events come from the read loop, not the UI thread
        _ping.Tick += async (_, _) =>
        {
            try { await _client.SendAsync("PING"); } catch (IOException) { }
        };
        _client.LineReceived += line => { if (line != "PONG") OnUi(() => Log(line)); };
        _client.Disconnected += () => OnUi(OnDisconnected);
        FormClosing += (_, _) => _client.Dispose();
    }

    async void OnConnectClick(object? sender, EventArgs e)
    {
        _connect.Enabled = false;
        _status.Text = "Connecting...";
        try
        {
            await _client.ConnectAsync(_host.Text, (int)_port.Value);
            if (_user.Text.Length > 0)
                await _client.SendAsync($"LOGIN {_user.Text}"); // placeholder: adapt to your protocol
            _status.Text = "Connected";
            _input.Enabled = _send.Enabled = true;
            _input.Focus();
        }
        catch (Exception ex)
        {
            _status.Text = "Connection failed: " + ex.Message;
            _connect.Enabled = true;
        }
    }

    async Task SendInputAsync()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0) return;
        _input.Clear();
        try
        {
            await _client.SendAsync(text);
            Log("> " + text);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            OnDisconnected();
        }
    }

    void OnDisconnected()
    {
        _status.Text = "Disconnected. Start the tunnel first.";
        _input.Enabled = _send.Enabled = false;
        _connect.Enabled = true;
    }

    void Log(string line)
    {
        _log.Items.Add(line);
        _log.TopIndex = _log.Items.Count - 1;
    }

    void OnUi(Action action)
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke(action);
    }
}