using Client.Core;

namespace Client.WinForms;

public sealed class MainForm : Form
{
    private readonly ChatClient _client = new();
    private readonly System.Windows.Forms.Timer _pingTimer = new() { Interval = 30_000 };
    private readonly TextBox _host = new() { Text = "localhost", Width = 150, PlaceholderText = "Server address" };
    private readonly NumericUpDown _port = new() { Minimum = 1, Maximum = 65535, Value = 5000, Width = 72 };
    private readonly TextBox _username = new() { Width = 125, PlaceholderText = "Username" };
    private readonly Button _connect = new() { Text = "Connect", AutoSize = true };
    private readonly TextBox _forumName = new() { Dock = DockStyle.Top, PlaceholderText = "Forum name", MaxLength = 80 };
    private readonly TextBox _forumDescription = new() { Dock = DockStyle.Top, PlaceholderText = "Short description (optional)", Multiline = true, Height = 72, MaxLength = 300, ScrollBars = ScrollBars.Vertical };
    private readonly Button _createForum = new() { Text = "Create forum", Dock = DockStyle.Top, Enabled = false };
    private readonly TabControl _feeds = new() { Dock = DockStyle.Fill };
    private readonly ListView _popular = NewForumList();
    private readonly ListView _recent = NewForumList();
    private readonly Label _forumTitle = new() { Text = "Choose a forum", AutoSize = true, Font = new Font(SystemFonts.DefaultFont, FontStyle.Bold) };
    private readonly Label _forumDescriptionLabel = new() { AutoSize = true, MaximumSize = new Size(600, 0) };
    private readonly Button _subscribe = new() { Text = "Subscribe", AutoSize = true, Enabled = false };
    private readonly ListView _messages = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.None };
    private readonly TextBox _messageBody = new() { Dock = DockStyle.Fill, Multiline = true, Height = 58, Enabled = false, MaxLength = 4000, PlaceholderText = "Subscribe to write a message" };
    private readonly Button _send = new() { Text = "Post", Dock = DockStyle.Right, Width = 76, Enabled = false };
    private readonly Button _refresh = new() { Text = "Refresh", AutoSize = true, Enabled = false };
    private readonly Label _status = new() { Text = "Disconnected. Enter the server address, port, and username.", AutoSize = true };
    private readonly HashSet<string> _messageIds = new HashSet<string>();
    private Forum? _currentForum;
    private SplitContainer? _contentSplit;
    private bool _subscribed;

    public MainForm()
    {
        Text = "Forum Pub/Sub";
        Size = new Size(1050, 720);
        MinimumSize = new Size(820, 560);
        BuildLayout();

        _connect.Click += async (sender, eventArgs) => await ConnectAsync();
        _createForum.Click += async (sender, eventArgs) => await CreateForumAsync();
        _subscribe.Click += async (sender, eventArgs) => await SubscribeAsync();
        _send.Click += async (sender, eventArgs) => await PublishAsync();
        _refresh.Click += async (sender, eventArgs) => await RefreshFeedsAsync();
        _messageBody.KeyDown += async (_, eventArgs) =>
        {
            if (eventArgs.KeyCode == Keys.Enter && eventArgs.Control)
            {
                eventArgs.SuppressKeyPress = true;
                await PublishAsync();
            }
        };
        _popular.DoubleClick += async (sender, eventArgs) => await OpenSelectedForumAsync(_popular);
        _recent.DoubleClick += async (sender, eventArgs) => await OpenSelectedForumAsync(_recent);
        _pingTimer.Tick += async (sender, eventArgs) => await PingAsync();
        _client.EventReceived += liveEvent => BeginOnUi(() => _ = HandleLiveEventAsync(liveEvent));
        _client.ProtocolWarning += message => BeginOnUi(() => SetStatus(message, true));
        _client.Disconnected += () => BeginOnUi(SetDisconnected);
        FormClosing += (sender, eventArgs) => _client.Dispose();
    }

    protected override void OnShown(EventArgs eventArgs)
    {
        base.OnShown(eventArgs);
        if (_contentSplit is null)
            return;

        _contentSplit.Panel1MinSize = 160;
        _contentSplit.Panel2MinSize = 200;
        int maximumTopPanelHeight = _contentSplit.ClientSize.Height - _contentSplit.Panel2MinSize - _contentSplit.SplitterWidth;
        if (maximumTopPanelHeight >= _contentSplit.Panel1MinSize)
            _contentSplit.SplitterDistance = Math.Min(250, maximumTopPanelHeight);
    }

    private void BuildLayout()
    {
        var connectionBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8, 7, 8, 0), WrapContents = false };
        connectionBar.Controls.AddRange(new Control[] { new Label { Text = "Server", AutoSize = true, Padding = new Padding(0, 5, 2, 0) }, _host, new Label { Text = "Port", AutoSize = true, Padding = new Padding(8, 5, 2, 0) }, _port, _username, _connect, _refresh });

        var createPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };
        createPanel.Controls.Add(_createForum);
        createPanel.Controls.Add(new Label { Text = "Create a forum", Dock = DockStyle.Top, Font = new Font(SystemFonts.DefaultFont, FontStyle.Bold), Height = 28 });
        createPanel.Controls.Add(_forumDescription);
        createPanel.Controls.Add(new Label { Text = "", Dock = DockStyle.Top, Height = 6 });
        createPanel.Controls.Add(_forumName);

        _feeds.TabPages.Add(NewFeedTab("Most commented", _popular));
        _feeds.TabPages.Add(NewFeedTab("Recently commented", _recent));

        _messages.Columns.Add("Messages", -2, HorizontalAlignment.Left);
        var forumHeader = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 60, Padding = new Padding(0, 5, 0, 0), WrapContents = false };
        var titleBlock = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Width = 560 };
        titleBlock.Controls.Add(_forumTitle);
        titleBlock.Controls.Add(_forumDescriptionLabel);
        forumHeader.Controls.Add(titleBlock);
        forumHeader.Controls.Add(_subscribe);

        var compose = new Panel { Dock = DockStyle.Bottom, Height = 68, Padding = new Padding(0, 6, 0, 0) };
        compose.Controls.Add(_messageBody);
        compose.Controls.Add(_send);
        var discussion = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
        discussion.Controls.Add(_messages);
        discussion.Controls.Add(compose);
        discussion.Controls.Add(forumHeader);

       var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        _contentSplit = split;
        _contentSplit = split;
        split.Panel1.Controls.Add(_feeds);
        split.Panel2.Controls.Add(discussion);

        var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 250));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.Controls.Add(createPanel, 0, 0);
        content.Controls.Add(split, 1, 0);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(connectionBar, 0, 0);
        root.Controls.Add(content, 0, 1);
        root.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 28, Padding = new Padding(8, 4, 8, 0), Controls = { _status } }, 0, 2);
        Controls.Add(root);
    }

    private static ListView NewForumList()
    {
        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false };
        list.Columns.Add("Forum", 200);
        list.Columns.Add("Description", 360);
        list.Columns.Add("Messages", 85, HorizontalAlignment.Right);
        list.Columns.Add("Last message", 150);
        return list;
    }

    private static TabPage NewFeedTab(string title, Control control)
    {
        var tab = new TabPage(title);
        tab.Controls.Add(control);
        return tab;
    }

    private async Task ConnectAsync()
    {
        if (string.IsNullOrWhiteSpace(_username.Text)) { SetStatus("Enter a username before connecting.", true); return; }
        _connect.Enabled = _host.Enabled = _port.Enabled = _username.Enabled = false;
        SetStatus("Connecting...");
        try
        {
            await _client.ConnectAsync(_host.Text, (int)_port.Value);
            await _client.CallAsync("Login", _username.Text.Trim());
            SetConnectedControls(true);
            _pingTimer.Start();
            SetStatus("Connected.");
            await RefreshFeedsAsync();
        }
        catch (Exception exception)
        {
            _client.Disconnect();
            SetDisconnected();
            SetStatus("Could not connect: " + FriendlyError(exception), true);
        }
    }

    private async Task RefreshFeedsAsync()
    {
        if (!_client.IsConnected) return;
        _refresh.Enabled = false;
        try
        {
            Response popular = await _client.CallAsync("ListMostCommentedForums", "20");
            Response recent = await _client.CallAsync("ListRecentlyCommentedForums", "20");
            FillForums(_popular, popular.DataAs<FeedData>().Forums);
            FillForums(_recent, recent.DataAs<FeedData>().Forums);
            SetStatus("Feed refreshed.");
        }
        catch (Exception exception) { SetStatus("Could not refresh the feed: " + FriendlyError(exception), true); }
        finally { _refresh.Enabled = _client.IsConnected; }
    }

    private async Task CreateForumAsync()
    {
        if (string.IsNullOrWhiteSpace(_forumName.Text)) { SetStatus("Enter a forum name.", true); return; }
        _createForum.Enabled = false;
        try
        {
            Response response = await _client.CallAsync("CreateForum", _forumName.Text.Trim(), _forumDescription.Text.Trim());
            Forum forum = response.DataAs<CreateForumData>().Forum;
            _forumName.Clear(); _forumDescription.Clear();
            await RefreshFeedsAsync();
            await OpenForumAsync(forum);
            SetStatus($"Created and subscribed to {forum.Name}.");
        }
        catch (Exception exception) { SetStatus("Could not create the forum: " + FriendlyError(exception), true); }
        finally { _createForum.Enabled = _client.IsConnected; }
    }

    private async Task OpenSelectedForumAsync(ListView list)
    {
        if (list.SelectedItems.Count == 1 && list.SelectedItems[0].Tag is Forum forum) await OpenForumAsync(forum);
    }

    private async Task OpenForumAsync(Forum forum)
    {
        try
        {
            Response response = await _client.CallAsync("GetForumHistory", forum.Id, "100");
            HistoryData data = response.DataAs<HistoryData>();
            _currentForum = data.Forum;
            _subscribed = data.Subscribed;
            _forumTitle.Text = data.Forum.Name;
            _forumDescriptionLabel.Text = string.IsNullOrWhiteSpace(data.Forum.Description) ? "No description" : data.Forum.Description;
            _messages.Items.Clear(); _messageIds.Clear();
            foreach (ForumMessage message in data.Messages) AddMessage(message);
            UpdateComposer();
            SetStatus(data.Messages.Count == 0 ? "This forum is empty. Be the first to post." : $"Opened {data.Forum.Name}.");
        }
        catch (Exception exception) { SetStatus("Could not open the forum: " + FriendlyError(exception), true); }
    }

    private async Task SubscribeAsync()
    {
        if (_currentForum is null) return;
        try
        {
            await _client.CallAsync("SubscribeForum", _currentForum.Id);
            _subscribed = true;
            UpdateComposer();
            SetStatus($"Subscribed to {_currentForum.Name}. You can now post.");
        }
        catch (Exception exception) { SetStatus("Could not subscribe: " + FriendlyError(exception), true); }
    }

    private async Task PublishAsync()
    {
        if (_currentForum is null || !_subscribed || string.IsNullOrWhiteSpace(_messageBody.Text)) return;
        string body = _messageBody.Text.Trim();
        _send.Enabled = false;
        try
        {
            await _client.CallAsync("PublishMessage", _currentForum.Id, body);
            _messageBody.Clear();
            SetStatus("Message posted.");
        }
        catch (ForumServerException exception) when (exception.Error == "broker_unavailable_message_saved")
        {
            _messageBody.Clear();
            SetStatus("Message saved and shown locally; live broker delivery is temporarily unavailable.", true);
        }
        catch (Exception exception) { SetStatus("Could not post: " + FriendlyError(exception), true); }
        finally { _send.Enabled = _subscribed && _client.IsConnected; }
    }

    private async Task HandleLiveEventAsync(LiveEventData liveEvent)
    {
        if (liveEvent.Event != "message" || liveEvent.Message is null) return;
        if (_currentForum?.Id == liveEvent.Message.ForumId) AddMessage(liveEvent.Message);
        await RefreshFeedsAsync();
    }

    private async Task PingAsync()
    {
        if (!_client.IsConnected) return;
        try { await _client.CallAsync("Ping"); }
        catch { SetDisconnected(); SetStatus("Connection lost. Check the server and reconnect.", true); }
    }

    private void FillForums(ListView list, IEnumerable<Forum> forums)
    {
        list.BeginUpdate(); list.Items.Clear();
        foreach (Forum forum in forums)
        {
            var item = new ListViewItem(forum.Name) { Tag = forum };
            item.SubItems.Add(forum.Description);
            item.SubItems.Add(forum.MessageCount.ToString());
            item.SubItems.Add(forum.LastMessageAt?.LocalDateTime.ToString("g") ?? "No messages yet");
            list.Items.Add(item);
        }
        list.EndUpdate();
    }

    private void AddMessage(ForumMessage message)
    {
        if (!_messageIds.Add(message.Id)) return;
        var item = new ListViewItem($"{message.CreatedAt.LocalDateTime:g}  {message.Author}:  {message.Body}") { Tag = message };
        _messages.Items.Add(item);
        if (_messages.Items.Count > 0) _messages.EnsureVisible(_messages.Items.Count - 1);
    }

    private void UpdateComposer()
    {
        bool canPost = _client.IsConnected && _currentForum is not null && _subscribed;
        _subscribe.Enabled = _client.IsConnected && _currentForum is not null && !_subscribed;
        _messageBody.Enabled = _send.Enabled = canPost;
        _messageBody.PlaceholderText = canPost ? "Write a message (Ctrl+Enter posts)" : "Subscribe to write a message";
    }

    private void SetConnectedControls(bool connected)
    {
        _connect.Enabled = !connected;
        _host.Enabled = _port.Enabled = _username.Enabled = !connected;
        _createForum.Enabled = _refresh.Enabled = connected;
        UpdateComposer();
    }

    private void SetDisconnected()
    {
        _pingTimer.Stop();
        _connect.Enabled = _host.Enabled = _port.Enabled = _username.Enabled = true;
        _createForum.Enabled = _refresh.Enabled = _subscribe.Enabled = _send.Enabled = _messageBody.Enabled = false;
        _messageBody.PlaceholderText = "Reconnect to write a message";
        _status.Text = "Disconnected. Check the server address and reconnect.";
    }

    private static string FriendlyError(Exception exception) => exception switch
    {
        ForumServerException serverException => serverException.Error switch
        {
            "invalid_username" => "Use 1–40 letters, digits, underscores, or hyphens for the username.",
            "forum_name_exists" => "A forum with that name already exists.",
            "not_subscribed" => "Subscribe to the forum before posting.",
            "forum_not_found" => "That forum no longer exists.",
            _ => serverException.Error.Replace('_', ' ')
        },
        TimeoutException => "The server did not respond in time.",
        _ => exception.Message
    };

    private void SetStatus(string message, bool isError = false) => _status.Text = (isError ? "Problem: " : "") + message;
    private void BeginOnUi(Action action) { if (IsHandleCreated && !IsDisposed) BeginInvoke(action); }
}
