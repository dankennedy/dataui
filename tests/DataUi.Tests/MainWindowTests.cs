using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AwesomeAssertions;
using DataUi.App;
using DataUi.App.Services;
using DataUi.App.ViewModels;
using DataUi.App.Views;
using DataUi.Core.Connections;
using DataUi.Core.Plans;

namespace DataUi.Tests;

public sealed class MainWindowTests
{
    [AvaloniaFact]
    public async Task Explorer_groups_connections_in_folders_and_lazily_loads_the_schema()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 10);
        var (window, viewModel) = await ShowMainWindowAsync(environment);

        var local = viewModel.Explorer.Nodes.Should().ContainSingle().Which.Should().BeOfType<FolderNodeViewModel>().Subject;
        local.Name.Should().Be("Local");
        var tests = local.Children.Should().ContainSingle().Which;
        tests.Name.Should().Be("Tests");
        var connection = tests.Children.Should().ContainSingle().Which.Should().BeOfType<ConnectionNodeViewModel>().Subject;

        connection.IsExpanded = true;
        await WaitUntil(() => connection.Children is [DatabaseNodeViewModel]);
        var database = connection.Children[0];
        database.IsExpanded = true;
        await WaitUntil(() => Objects(database).Count == 3);

        database.Children.Select(node => (node.Name, node.Kind, node.Badge)).Should().Equal(
            ("Tables", ExplorerNodeKind.ObjectGroup, "2"),
            ("Views", ExplorerNodeKind.ObjectGroup, "1"));
        Objects(database).Select(node => (node.Name, node.Kind)).Should().Equal(
            ("customer", ExplorerNodeKind.Table),
            ("orders", ExplorerNodeKind.Table),
            ("order_summary", ExplorerNodeKind.View));
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_filter_searches_cached_schemas_shows_only_matches_and_restores_the_tree_when_cleared()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var neverOpened = new ConnectionProfile
        {
            Name = "Never opened", Platform = DatabasePlatformKind.PostgreSql, Authentication = AuthenticationKind.Password, Host = "pg01",
        };
        var (window, viewModel) = await ShowMainWindowAsync(environment, neverOpened);
        var database = await ExpandToDatabaseAsync(viewModel);
        database.IsExpanded = true;
        await WaitUntil(() => database.Children.Count == 2);
        var connection = database.Parent!;
        connection.IsExpanded = false;
        var other = viewModel.Explorer.Nodes.OfType<ConnectionNodeViewModel>().Single();

        viewModel.Explorer.FilterText = "ORD";
        await viewModel.Explorer.FilterApplied;
        Dispatcher.UIThread.RunJobs();

        connection.IsExpanded.Should().BeTrue();
        other.IsVisible.Should().BeFalse("nothing is cached for it, and filtering never connects");
        database.DisplayBadge.Should().Be("2 of 3");
        var tables = database.Children.Single(node => node.Name == "Tables");
        (tables.IsExpanded, tables.DisplayBadge).Should().Be((true, "1 of 2"));
        tables.Children.Select(node => node.Name).Should().Equal("orders");
        database.Children.Single(node => node.Name == "Views").Children.Single().IsVisible.Should().BeTrue();
        viewModel.Explorer.FilterStatus.Should().BeNull();
        SaveFrame(window, "main-window-explorer-filter.png");

        viewModel.Explorer.FilterText = "zzz";
        await viewModel.Explorer.FilterApplied;
        database.Parent!.IsVisible.Should().BeFalse();
        viewModel.Explorer.FilterStatus.Should().StartWith("No matches");

        viewModel.Explorer.ClearFilterCommand.Execute(null);
        await viewModel.Explorer.FilterApplied;
        viewModel.Explorer.Nodes.SelectMany(node => node.SelfAndLoadedDescendants()).Should().OnlyContain(node => node.IsVisible && node.FilterBadge == null);
        (connection.IsExpanded, database.IsExpanded, tables.IsExpanded).Should().Be((false, true, false), "the tree is as it was before filtering");
        database.DisplayBadge.Should().Be("3");
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_estimated_plan_shows_operators_and_findings_and_copies_a_full_brief_for_an_AI()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 10);
        var dialogs = new FakeDialogService();
        var (window, viewModel) = await ShowMainWindowAsync(environment, dialogs);
        viewModel.Explorer.SelectedNode = await ExpandToDatabaseAsync(viewModel);
        viewModel.OpenConsoleCommand.Execute(null);
        var document = viewModel.SelectedConsole!;
        await document.DatabasesLoaded;
        const string sql = "SELECT c.name, o.total FROM orders AS o JOIN customer AS c ON c.customer_id = o.customer_id WHERE o.note LIKE '%gift%' ORDER BY o.total";

        await document.ExplainEstimatedCommand.ExecuteAsync(sql);
        Dispatcher.UIThread.RunJobs();

        var plan = document.OutputTabs.OfType<PlanTabViewModel>().Should().ContainSingle().Subject;
        document.SelectedOutputTab.Should().Be(plan);
        plan.Header.Should().Be("Estimated plan");
        plan.Rows.Where(row => !row.IsStatement).Select(row => row.Node!.Access).Should().Contain([PlanAccess.Scan, PlanAccess.Seek]);
        plan.Tables.Select(table => table.Table).Should().BeEquivalentTo(["orders", "customer"]);
        plan.Tables.Should().OnlyContain(table => table.Ddl!.StartsWith("CREATE TABLE", StringComparison.Ordinal));
        plan.Findings.Should().NotBeEmpty("SQLite sorts with a temporary B-tree, which the checks point out");
        SaveFrame(window, "main-window-plan.png");

        // Dragging the splitter between operators and details must not squeeze either away, and the
        // details fill the height they are given rather than sitting in the middle of it.
        var planView = window.GetVisualDescendants().OfType<PlanView>().Single();
        var grid = planView.FindControl<Grid>("PlanGrid")!;
        (grid.RowDefinitions[2].MinHeight, grid.RowDefinitions[4].MinHeight).Should().Be((72, 48));
        grid.RowDefinitions[4].Height = new GridLength(150);
        window.UpdateLayout();
        var details = planView.FindControl<SelectableTextBlock>("DetailsText")!.FindAncestorOfType<ScrollViewer>()!;
        details.Bounds.Height.Should().BeApproximately(150, 1);

        await plan.CopyForAiCommand.ExecuteAsync(null);

        dialogs.Clipboard.OfType<string>().Last().Should().StartWith("# Query plan review")
            .And.Contain(sql)
            .And.Contain("CREATE TABLE orders")
            .And.Contain("## Raw plan");
        plan.Status.Should().StartWith("Copied for an AI assistant");
        document.SupportsActualPlan.Should().BeFalse("SQLite has only estimated plans");
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_plan_set_as_baseline_in_one_console_is_compared_with_a_later_plan_from_another()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 10);
        var dialogs = new FakeDialogService();
        var (window, viewModel) = await ShowMainWindowAsync(environment, dialogs);
        viewModel.Explorer.SelectedNode = await ExpandToDatabaseAsync(viewModel);
        const string sql = "SELECT total FROM orders WHERE customer_id = 1";

        viewModel.OpenConsoleCommand.Execute(null);
        var first = viewModel.SelectedConsole!;
        await first.DatabasesLoaded;
        await first.ExplainEstimatedCommand.ExecuteAsync(sql);
        var baseline = first.OutputTabs.OfType<PlanTabViewModel>().Single();
        baseline.ToggleBaselineCommand.Execute(null);
        (baseline.IsBaseline, baseline.BaselineButtonText, baseline.HasComparison).Should().Be((true, "Clear baseline", false));

        viewModel.OpenConsoleCommand.Execute(null);
        var second = viewModel.SelectedConsole!;
        await second.DatabasesLoaded;
        await second.ExecuteCommand.ExecuteAsync("CREATE INDEX ix_orders_customer ON orders (customer_id)");
        await second.ExplainEstimatedCommand.ExecuteAsync(sql);
        Dispatcher.UIThread.RunJobs();

        var candidate = second.OutputTabs.OfType<PlanTabViewModel>().Single();
        candidate.HasComparison.Should().BeTrue();
        candidate.Comparison!.Verdict.Should().Be(PlanVerdict.Better);
        candidate.Comparison.Headline.Should().StartWith("Better: orders: Scan").And.Contain("Seek (ix_orders_customer)");
        candidate.BaselineLabel.Should().StartWith("console_1 [Sample] at ").And.EndWith(sql);
        SaveFrame(window, "main-window-plan-comparison.png");

        await candidate.CopyComparisonForAiCommand.ExecuteAsync(null);
        dialogs.Clipboard.OfType<string>().Last().Should().StartWith("# Query plan comparison")
            .And.Contain("## Baseline: console_1 [Sample]")
            .And.Contain("## This plan: console_2 [Sample]");

        baseline.ToggleBaselineCommand.Execute(null);
        (baseline.IsBaseline, candidate.HasComparison).Should().Be((false, false));
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_console_opens_only_on_a_connection_and_offers_no_connection_choice()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 10);
        var (window, viewModel) = await ShowMainWindowAsync(environment);

        viewModel.Documents.Should().BeEmpty();
        viewModel.OpenConsoleCommand.CanExecute(null).Should().BeFalse();

        viewModel.Explorer.SelectedNode = await ExpandToDatabaseAsync(viewModel);
        viewModel.OpenConsoleCommand.CanExecute(null).Should().BeTrue();
        viewModel.OpenConsoleCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        viewModel.SelectedConsole!.Header.Should().Be("console_1 [Sample]");
        window.GetVisualDescendants().OfType<ComboBox>().Select(box => box.Name).Should().Equal("DatabasePicker", "RowLimitPicker");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Connections_show_their_platform_logo_and_Azure_SQL_is_told_apart_by_host()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        ConnectionProfile Server(string name, DatabasePlatformKind platform, string host) => new()
        {
            Name = name, Platform = platform, Authentication = AuthenticationKind.Password, Host = host,
        };
        var (window, viewModel) = await ShowMainWindowAsync(
            environment,
            Server("Azure", DatabasePlatformKind.SqlServer, "tcp:example.database.windows.net"),
            Server("On premises", DatabasePlatformKind.SqlServer, "sql01"),
            Server("Postgres", DatabasePlatformKind.PostgreSql, "pg01"),
            Server("MySQL", DatabasePlatformKind.MySql, "my01"),
            new ConnectionProfile { Name = "D1", Platform = DatabasePlatformKind.CloudflareD1, Authentication = AuthenticationKind.CloudflareLogin });

        var connections = viewModel.Explorer.Nodes.OfType<ConnectionNodeViewModel>().ToDictionary(node => node.Name);
        connections["Azure"].IconKey.Should().Be("IconPlatformAzureSql");
        connections["On premises"].IconKey.Should().Be("IconPlatformSqlServer");
        connections["Postgres"].IconKey.Should().Be("IconPlatformPostgreSql");
        connections["MySQL"].IconKey.Should().Be("IconPlatformMySql");
        connections["D1"].IconKey.Should().Be("IconPlatformCloudflare");
        var sqlite = viewModel.Explorer.Nodes.OfType<FolderNodeViewModel>().Single().Children.Single().Children.Single();
        sqlite.IconKey.Should().Be("IconPlatformSqlite");
        foreach (var key in new[] { "IconPlatformAzureSql", "IconPlatformSqlServer", "IconPlatformPostgreSql", "IconPlatformMySql", "IconPlatformSqlite", "IconPlatformCloudflare" })
        {
            window.FindResource(key).Should().BeAssignableTo<Avalonia.Media.Geometry>().Which.Bounds.Width.Should().BeGreaterThan(5, key);
        }

        SaveFrame(window, "main-window-platform-icons.png");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Double_clicking_a_view_opens_its_definition_in_a_new_console()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var (window, viewModel) = await ShowMainWindowAsync(environment);
        var database = await ExpandToDatabaseAsync(viewModel);
        database.IsExpanded = true;
        await WaitUntil(() => Objects(database).Count == 3);

        viewModel.Explorer.SelectedNode = Objects(database).Single(node => node.Name == "order_summary");
        await viewModel.OpenDefinitionCommand.ExecuteAsync(null);

        var document = viewModel.SelectedConsole!;
        document.Header.Should().Be("order_summary [Sample]");
        document.Document.Text.Should().StartWith("CREATE VIEW order_summary AS SELECT customer_id").And.EndWith(";");
        await document.DatabasesLoaded;
        document.SelectedDatabase.Should().Be("main");
        window.Close();
    }

    [AvaloniaFact]
    public async Task DDL_in_a_console_refreshes_the_explorer_and_keeps_expanded_nodes_open()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var (window, viewModel) = await ShowMainWindowAsync(environment);
        var database = await ExpandToDatabaseAsync(viewModel);
        database.IsExpanded = true;
        await WaitUntil(() => Objects(database).Count == 3);
        Objects(database).Single(node => node.Name == "customer").IsExpanded = true;

        viewModel.Explorer.SelectedNode = database;
        viewModel.OpenConsoleCommand.Execute(null);
        var document = viewModel.SelectedConsole!;
        await document.DatabasesLoaded;
        document.ExecuteCommand.Execute("CREATE TABLE widget (widget_id INTEGER PRIMARY KEY)");

        await WaitUntil(() => Objects(database).Any(node => node.Name == "widget"));
        Objects(database).Single(node => node.Name == "customer").IsExpanded.Should().BeTrue();
        (await environment.Store.GetSchemaAsync(environment.SampleProfile.Id, "main"))!.Objects.Should().Contain(item => item.Name == "widget");
        await WaitUntil(() => viewModel.StatusText == "Refreshed Sample after a schema change.");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Ctrl_H_searches_history_and_inserts_the_chosen_sql_at_the_caret_with_its_line_endings()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        HistorySearchViewModel? shown = null;
        var dialogs = new FakeDialogService
        {
            PickFromHistory = async search =>
            {
                shown = search;
                await search.Searched;
                search.SearchText = "ORDERS";
                await search.Searched;
                return search.SelectedItem?.Sql;
            },
        };
        var postgres = new ConnectionProfile { Name = "Postgres", Platform = DatabasePlatformKind.PostgreSql, Authentication = AuthenticationKind.Password, Host = "pg01" };
        var (window, viewModel) = await ShowMainWindowAsync(environment, dialogs, postgres);
        await environment.Store.AddAsync(new Core.Execution.QueryHistoryEntry(
            postgres.Id, "sales", "select * from orders -- another dialect", DateTimeOffset.Now, TimeSpan.Zero, 0, Core.Execution.ExecutionStatus.Succeeded, null));
        viewModel.Explorer.SelectedNode = await ExpandToDatabaseAsync(viewModel);
        viewModel.OpenConsoleCommand.Execute(null);
        var document = viewModel.SelectedConsole!;
        await document.DatabasesLoaded;
        Dispatcher.UIThread.RunJobs();
        const string query = "select *\r\nfrom orders\r\nwhere order_id = 1";
        foreach (var sql in new[] { query, "select 1", query })
        {
            document.ExecuteCommand.Execute(sql);
            await WaitUntil(() => !document.IsExecuting);
        }

        var editor = window.GetVisualDescendants().OfType<TextEditor>().Single();
        editor.Text = "-- before\n-- after";
        editor.CaretOffset = "-- before\n".Length;
        editor.TextArea.Focus();
        window.KeyPressQwerty(PhysicalKey.H, RawInputModifiers.Control);
        await WaitUntil(() => editor.Text.Length > "-- before\n-- after".Length);

        shown!.FromDate.Should().Be(DateTime.Today.AddMonths(-1));
        shown.ToDate.Should().Be(DateTime.Today);
        shown.Items.Should().ContainSingle("the query ran twice but is listed once, select 1 does not match, and PostgreSQL history is another dialect")
            .Which.Connection.Should().Be("Sample · main");
        editor.Text.Should().Be("-- before\n" + query + "-- after");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Ctrl_C_cancels_a_running_query_even_with_its_sql_selected()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var (window, viewModel) = await ShowMainWindowAsync(environment);
        viewModel.Explorer.SelectedNode = await ExpandToDatabaseAsync(viewModel);
        viewModel.OpenConsoleCommand.Execute(null);
        var document = viewModel.SelectedConsole!;
        await document.DatabasesLoaded;
        Dispatcher.UIThread.RunJobs();
        var editor = window.GetVisualDescendants().OfType<TextEditor>().Single();
        editor.Text = "WITH RECURSIVE n(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM n) SELECT count(*) FROM n";

        document.ExecuteCommand.Execute(editor.Text);
        await WaitUntil(() => document.IsExecuting);
        editor.TextArea.Focus();
        editor.Select(0, editor.Text.Length);
        window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
        await WaitUntil(() => !document.IsExecuting);

        document.Messages.Messages.Select(message => message.Text).Should().Contain(["Cancelling…", "Execution cancelled."]);
        window.Close();
    }

    [AvaloniaFact]
    public async Task F1_opens_the_official_page_for_the_keyword_at_the_caret_and_closes_again()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var (window, viewModel) = await ShowMainWindowAsync(environment);
        viewModel.Explorer.SelectedNode = await ExpandToDatabaseAsync(viewModel);
        viewModel.OpenConsoleCommand.Execute(null);
        var document = viewModel.SelectedConsole!;
        await document.DatabasesLoaded;
        Dispatcher.UIThread.RunJobs();
        var editor = window.GetVisualDescendants().OfType<TextEditor>().Single();
        editor.Text = "PRAGMA table_info(orders);\nSELECT group_concat(note) FROM orders";
        editor.CaretOffset = 2;
        editor.TextArea.Focus();

        window.KeyPressQwerty(PhysicalKey.F1, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        document.IsHelpOpen.Should().BeTrue();
        document.HelpTopic!.Url.Should().Be(new Uri("https://sqlite.org/pragma.html"));
        var panel = window.GetVisualDescendants().OfType<SyntaxHelpPanel>().Single();
        panel.IsVisible.Should().BeTrue();
        panel.WebView.Should().NotBeNull();
        panel.Bounds.Width.Should().BeGreaterThan(200);

        editor.CaretOffset = editor.Text.IndexOf("group_concat", StringComparison.Ordinal) + 3;
        await WaitUntil(() => document.HelpTopic.Title == "GROUP CONCAT");
        document.HelpTopic.Url.Should().Be(new Uri("https://sqlite.org/lang_aggfunc.html#group_concat"));
        SaveFrame(window, "main-window-syntax-help.png");

        editor.Text = "create table widget (id int)";
        editor.Select(0, "create table ".Length); // The caret ends on "widget", which has no page.
        await WaitUntil(() => document.HelpTopic.Title == "CREATE TABLE");
        document.HelpTopic.Url.Should().Be(new Uri("https://sqlite.org/lang_createtable.html"));
        editor.SelectionLength = 0;

        window.KeyPressQwerty(PhysicalKey.F1, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        document.IsHelpOpen.Should().BeFalse();
        panel.IsVisible.Should().BeFalse();
        window.Close();
    }

    [AvaloniaFact]
    public async Task Typing_offers_tables_after_FROM_and_columns_after_an_alias_and_dot()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var (window, viewModel) = await ShowMainWindowAsync(environment);
        viewModel.Explorer.SelectedNode = await ExpandToDatabaseAsync(viewModel);
        viewModel.OpenConsoleCommand.Execute(null);
        await viewModel.SelectedConsole!.DatabasesLoaded;
        Dispatcher.UIThread.RunJobs();
        var view = window.GetVisualDescendants().OfType<QueryEditorView>().Single();
        var editor = window.GetVisualDescendants().OfType<TextEditor>().Single();
        editor.TextArea.Focus();

        Type(window, "SELECT * FROM ");
        await WaitUntil(() => view.Completion is not null);
        view.Completion!.CompletionList.CompletionData.Select(item => item.Text).Should().Equal("customer", "orders", "order_summary");
        SaveFrame(window, "main-window-completion.png");

        Type(window, "orders");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        editor.Text.Should().Be("SELECT * FROM orders");
        view.Completion.Should().BeNull();

        Type(window, " o WHERE o.");
        await WaitUntil(() => view.Completion is not null);
        view.Completion!.CompletionList.CompletionData.Select(item => item.Text).Should().Equal("order_id", "customer_id", "total", "note");
        Type(window, "to");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        editor.Text.Should().Be("SELECT * FROM orders o WHERE o.total");
        window.Close();
    }

    private static void Type(Window window, string text)
    {
        foreach (var character in text)
        {
            window.KeyTextInput(character.ToString());
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Relationship_diagram_expands_arranges_and_exports_a_table_and_its_referrers()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        await using (var connection = await environment.Connections.OpenAsync(environment.SampleProfile, "main", CancellationToken.None))
        await using (var create = connection.CreateCommand())
        {
            create.CommandText = "CREATE TABLE note (note_id INTEGER PRIMARY KEY, customer_id INTEGER REFERENCES customer (customer_id), body TEXT)";
            await create.ExecuteNonQueryAsync();
        }

        var imagePath = Path.Combine(environment.Directory, "diagram.png");
        var dialogs = new FakeDialogService { ImageSavePath = imagePath };
        var (window, viewModel) = await ShowMainWindowAsync(environment, dialogs);
        var database = await ExpandToDatabaseAsync(viewModel);
        database.IsExpanded = true;
        await WaitUntil(() => Objects(database).Any(node => node.Name == "note"));
        viewModel.Explorer.SelectedNode = Objects(database).Single(node => node.Name == "customer");

        viewModel.OpenRelationshipsCommand.Execute(null);
        var diagram = viewModel.SelectedDocument.Should().BeOfType<DiagramDocumentViewModel>().Subject;
        await diagram.Loaded;
        Dispatcher.UIThread.RunJobs();

        diagram.Header.Should().Be("main relationships [Sample]");
        window.FindControl<GridSplitter>("OutputSplitter")!.IsVisible.Should().BeFalse("a diagram uses the full height");
        var customer = diagram.Nodes.Should().ContainSingle().Subject;
        customer.Rows.Select(row => row.Text).Should().Equal("customer_id", "name", "email", "referenced by 2 tables");
        customer.Rows[0].IsPrimaryKey.Should().BeTrue();

        // Click the + on "referenced by" in the drawn canvas.
        var canvas = window.GetVisualDescendants().OfType<RelationshipDiagram>().Single();
        var position = diagram.PositionOf(customer.Table);
        var referencedBy = customer.Rows[^1];
        var toggleCentre = new Point(
            20 + position.X + customer.Size.Width - DiagramDocumentViewModel.Padding - (DiagramDocumentViewModel.ToggleSize / 2),
            20 + position.Y + referencedBy.Top + (DiagramDocumentViewModel.RowHeight / 2));
        Click(window, canvas.TranslatePoint(toggleCentre, window)!.Value);

        diagram.Nodes.Select(node => node.Table.Name).Should().Equal("customer", "note", "orders");
        diagram.Edges.Select(edge => (edge.FromTable, edge.IsInferred)).Should().BeEquivalentTo([("orders", true), ("note", false)]);

        diagram.AutoArrangeCommand.Execute(null);
        diagram.PositionOf(customer.Table).X.Should().BeGreaterThan(diagram.PositionOf(diagram.Graph!.Find(null, "orders")!).X, "referenced tables go to the right");
        SaveFrame(window, "main-window-relationships.png");

        // Dragging a table moves it, and its connector follows while the other end stays put.
        var note = diagram.Graph.Find(null, "note")!;
        var noteEdge = diagram.Edges.Single(edge => edge.FromTable == "note");
        var connectorBefore = canvas.ConnectorOf(noteEdge)!.Value;
        var noteBefore = diagram.PositionOf(note);
        var grab = canvas.ToScreen(noteBefore + new Vector(12, 12));
        window.MouseDown(canvas.TranslatePoint(grab, window)!.Value, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(canvas.TranslatePoint(grab + new Vector(0, 150), window)!.Value, RawInputModifiers.LeftMouseButton);
        window.MouseUp(canvas.TranslatePoint(grab + new Vector(0, 150), window)!.Value, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        var moved = 150 / canvas.Zoom;
        diagram.PositionOf(note).Y.Should().BeApproximately(noteBefore.Y + moved, 0.5);
        var connectorAfter = canvas.ConnectorOf(noteEdge)!.Value;
        connectorAfter.Start.Y.Should().BeApproximately(connectorBefore.Start.Y + moved, 0.5, "the connector leaves the dragged table's customer_id row");
        connectorAfter.End.Should().Be(connectorBefore.End, "the referenced table did not move");

        // Zoom: the toolbar buttons, the keyboard and Ctrl+wheel, with the level shown.
        var zoomText = window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "ZoomText");
        canvas.ResetZoom();
        zoomText.Text.Should().Be(1.0.ToString("P0", System.Globalization.CultureInfo.CurrentCulture));
        Click(window, Centre(window, window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ZoomInButton")));
        canvas.Zoom.Should().BeApproximately(1.25, 0.001);
        Click(window, Centre(window, window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ZoomOutButton")));
        Click(window, Centre(window, window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ZoomOutButton")));
        canvas.Zoom.Should().BeApproximately(0.8, 0.001);
        zoomText.Text.Should().Be(0.8.ToString("P0", System.Globalization.CultureInfo.CurrentCulture));
        canvas.Focus();
        window.KeyPressQwerty(PhysicalKey.Equal, RawInputModifiers.Control);
        canvas.Zoom.Should().BeApproximately(1.0, 0.001);
        window.KeyPressQwerty(PhysicalKey.Minus, RawInputModifiers.Control);
        canvas.Zoom.Should().BeApproximately(0.8, 0.001);
        window.KeyPressQwerty(PhysicalKey.Digit0, RawInputModifiers.Control);
        canvas.Zoom.Should().Be(1);
        window.MouseWheel(canvas.TranslatePoint(new Point(200, 200), window)!.Value, new Vector(0, 2), RawInputModifiers.Control);
        canvas.Zoom.Should().BeApproximately(1.15 * 1.15, 0.001);
        for (var press = 0; press < 20; press++)
        {
            canvas.ZoomIn();
        }

        canvas.Zoom.Should().Be(RelationshipDiagram.MaximumZoom, "zoom has limits");
        canvas.FitToView();

        diagram.SelectedDisplay = DiagramDisplayOption.All[0];
        diagram.Nodes.Should().OnlyContain(node => node.Rows.Count == 0);
        diagram.Nodes.Single(node => node.Table.Name == "customer").HasHeaderToggle.Should().BeTrue();

        await diagram.SaveImageCommand.ExecuteAsync(null);
        File.Exists(imagePath).Should().BeTrue();
        new FileInfo(imagePath).Length.Should().BeGreaterThan(1_000);
        dialogs.SuggestedImageName.Should().MatchRegex(@"^main\.\d{8}-\d{6}\.png$");
        dialogs.Clipboard.Should().Contain(imagePath);
        await diagram.CopyImageCommand.ExecuteAsync(null);
        dialogs.Clipboard[^1].Should().BeOfType<PixelSize>().Which.Width.Should().BeGreaterThan(200);

        diagram.ToggleAll(customer.Table);
        diagram.Nodes.Should().ContainSingle("collapsing removes the tables it added");
        diagram.AddTable("orders").Should().BeTrue();
        diagram.Nodes.Select(node => node.Table.Name).Should().Equal("customer", "orders");

        diagram.TableNames[0].Should().Be(DiagramDocumentViewModel.AllTables);
        diagram.AddTable(DiagramDocumentViewModel.AllTables).Should().BeTrue();
        diagram.Nodes.Select(node => node.Table.Name).Should().BeEquivalentTo(["customer", "orders", "note"], "every table, but not the view");
        diagram.Edges.Should().HaveCount(2);
        diagram.StatusText.Should().Be("Showing 3 tables and 2 relationships.");
        window.Close();
    }

    private static Point Centre(Window window, Control control) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static void Click(Window window, Point point)
    {
        window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Ctrl_E_exports_the_selected_query_to_csv_with_every_row()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1_000);
        var exportPath = Path.Combine(environment.Directory, "exports", "orders.csv");
        ExportDialogViewModel? shown = null;
        var dialogs = new FakeDialogService
        {
            ShowExport = export =>
            {
                shown = export;
                export.SelectedFormat = ExportFormatOption.All[2];
                export.FilePath.Should().EndWith(".jsonl", "the extension follows the format");
                export.SelectedFormat = ExportFormatOption.All[0];
                export.FilePath = exportPath;
                return export.Accept();
            },
        };
        var (window, viewModel) = await ShowMainWindowAsync(environment, dialogs);
        viewModel.Explorer.SelectedNode = await ExpandToDatabaseAsync(viewModel);
        viewModel.OpenConsoleCommand.Execute(null);
        var document = viewModel.SelectedConsole!;
        await document.DatabasesLoaded;
        Dispatcher.UIThread.RunJobs();
        var editor = window.GetVisualDescendants().OfType<TextEditor>().Single();
        editor.Text = "select 1;\nselect order_id, note from orders";
        editor.Select("select 1;\n".Length, editor.Text.Length - "select 1;\n".Length);
        editor.TextArea.Focus();

        window.KeyPressQwerty(PhysicalKey.E, RawInputModifiers.Control);
        await WaitUntil(() => File.Exists(exportPath) && !document.IsExecuting);

        shown!.Options.Should().Be(new Core.Export.ExportOptions(Core.Export.ExportFormat.Csv, IncludeHeaders: true, QuoteAll: false));
        var lines = await File.ReadAllLinesAsync(exportPath);
        lines.Should().HaveCount(1_001, "the console's 500-row limit does not apply to exports");
        lines[0].Should().Be("order_id,note");
        document.Messages.Messages.Should().Contain(message => message.Text.StartsWith("Exported 1,000 rows in", StringComparison.Ordinal));
        document.ExportStatus.Should().Be("Exported 1,000 rows");
        Dispatcher.UIThread.RunJobs();
        window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "ExportStatusText").Text.Should().Be("Exported 1,000 rows");
        window.Close();
    }

    [Fact]
    public void The_export_dialog_suggests_a_timestamped_csv_in_documents_by_default()
    {
        var export = new ExportDialogViewModel(new FakeDialogService(), "sales", new FixedTime(new DateTimeOffset(2026, 12, 3, 14, 5, 9, TimeSpan.Zero)));

        export.FilePath.Should().EndWith("sales.20261203-140509.csv");
        export.IsDelimited.Should().BeTrue();
        export.SelectedFormat = ExportFormatOption.All[2];
        export.IsDelimited.Should().BeFalse("headers and quoting do not apply to JSON Lines");
        export.FilePath = "relative.csv";
        export.Accept().Should().BeFalse();
        export.Error.Should().Be("Enter the full path of the file to write.");
    }

    [AvaloniaFact]
    public void The_export_dialog_renders()
    {
        var window = new ExportWindow { DataContext = new ExportDialogViewModel(new FakeDialogService(), "sales") };
        window.Show();
        SaveFrame(window, "export-dialog.png");
        window.Close();
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    [AvaloniaFact]
    public async Task Ctrl_D_selects_each_next_occurrence_and_typing_edits_them_all()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var (window, editor, view) = await OpenConsoleEditorAsync(environment);
        editor.Text = "select HotelJobEntry.id from HotelJobEntry e join HotelJobEntryLine l on l.id = hoteljobentry.id";
        editor.CaretOffset = "select Hotel".Length;
        editor.TextArea.Focus();

        window.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.Control);
        editor.SelectedText.Should().Be("HotelJobEntry", "the first Ctrl+D selects the word at the caret");
        window.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.Control);
        window.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        view.MultiSelection.Ranges.Should().HaveCount(3, "HotelJobEntryLine is not the same word, and case is ignored");
        SaveFrame(window, "editor-multi-selection.png");

        foreach (var character in "Booking")
        {
            window.KeyTextInput(character.ToString());
        }

        editor.Text.Should().Be("select Booking.id from Booking e join HotelJobEntryLine l on l.id = Booking.id");
        window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
        editor.Text.Should().Be("select Bookin.id from Bookin e join HotelJobEntryLine l on l.id = Bookin.id");

        window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
        editor.Text.Should().Be("select Booking.id from Booking e join HotelJobEntryLine l on l.id = Booking.id", "each edit is one undo step");
        view.MultiSelection.IsActive.Should().BeFalse("undo returns to a single caret");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Ctrl_D_on_text_the_user_selected_finds_it_inside_longer_names_too()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var (window, editor, view) = await OpenConsoleEditorAsync(environment);
        editor.Text = "SELECT * FROM dbo.WaypointJobEntry wje INNER JOIN dbo.Waypoint w ON wje.WaypointJobEntryId = w.WaypointJobEntryId";
        editor.Select("SELECT * FROM dbo.".Length, "Waypoint".Length);
        editor.TextArea.Focus();

        for (var press = 0; press < 5; press++)
        {
            window.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.Control);
        }

        view.MultiSelection.Ranges.Should().HaveCount(4, "every Waypoint, including inside WaypointJobEntry and WaypointJobEntryId");
        view.MultiSelection.Ranges.Should().OnlyContain(range => editor.Document.GetText(range.Offset, range.Length) == "Waypoint");
        foreach (var character in "Stop")
        {
            window.KeyTextInput(character.ToString());
        }

        editor.Text.Should().Be("SELECT * FROM dbo.StopJobEntry wje INNER JOIN dbo.Stop w ON wje.StopJobEntryId = w.StopJobEntryId");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Copy_cut_and_paste_work_in_the_editor_and_across_Ctrl_D_selections()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var (window, editor, view) = await OpenConsoleEditorAsync(environment);
        var clipboard = window.Clipboard!;
        editor.Text = "select alpha, beta from gamma";
        editor.TextArea.Focus();

        editor.Select(7, 5);
        window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
        (await clipboard.TryGetTextAsync()).Should().Be("alpha");
        editor.Select(14, 4);
        window.KeyPressQwerty(PhysicalKey.X, RawInputModifiers.Control);
        editor.Text.Should().Be("select alpha,  from gamma");
        editor.SelectionLength = 0;
        editor.CaretOffset = editor.Text.Length;
        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        await WaitUntil(() => editor.Text == "select alpha,  from gammabeta");

        // Three Ctrl+D selections: cut takes all three, one per line, and paste puts each back.
        editor.Text = "x id, y id, z id";
        editor.Select(2, 2);
        window.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.Control);
        window.KeyPressQwerty(PhysicalKey.D, RawInputModifiers.Control);
        view.MultiSelection.Ranges.Should().HaveCount(3);
        window.KeyPressQwerty(PhysicalKey.X, RawInputModifiers.Control);
        await WaitUntil(() => editor.Text == "x , y , z ");
        (await clipboard.TryGetTextAsync())!.ReplaceLineEndings("\n").Should().Be("id\nid\nid");
        await clipboard.SetTextAsync("a\nb\nc");
        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        await WaitUntil(() => editor.Text == "x a, y b, z c");

        await clipboard.SetTextAsync("q");
        window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
        await WaitUntil(() => editor.Text == "x aq, y bq, z cq"); // One line pastes into every caret.
        window.Close();
    }

    [AvaloniaFact]
    public async Task Ctrl_slash_toggles_line_comments_on_the_selected_lines_as_one_undo_step()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var (window, editor, _) = await OpenConsoleEditorAsync(environment);
        editor.Text = "select *\nfrom orders\nwhere total > 1";
        editor.Select(2, "select *\nfrom".Length - 2);
        editor.TextArea.Focus();

        window.KeyPressQwerty(PhysicalKey.Slash, RawInputModifiers.Control);
        editor.Text.Should().Be("-- select *\n-- from orders\nwhere total > 1");
        editor.SelectedText.Should().Be("-- select *\n-- from orders", "the commented lines stay selected");

        window.KeyPressQwerty(PhysicalKey.Slash, RawInputModifiers.Control);
        editor.Text.Should().Be("select *\nfrom orders\nwhere total > 1");
        window.KeyPressQwerty(PhysicalKey.Slash, RawInputModifiers.Control);
        window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
        editor.Text.Should().Be("select *\nfrom orders\nwhere total > 1", "one Ctrl+Z undoes a whole toggle");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Ctrl_Alt_L_formats_the_console_and_one_undo_restores_it()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var (window, editor, _) = await OpenConsoleEditorAsync(environment);
        const string messy = "select order_id,total from orders where total>1 order by total";
        editor.Text = messy;
        editor.TextArea.Focus();

        window.KeyPressQwerty(PhysicalKey.L, RawInputModifiers.Control | RawInputModifiers.Alt);

        editor.Text.ReplaceLineEndings("\n").Should().Be("SELECT\n    order_id,\n    total\nFROM\n    orders\nWHERE\n    total > 1\nORDER BY\n    total");
        window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
        editor.Text.Should().Be(messy, "formatting is one undo step");

        editor.Text = "-- keep\nselect 1;\nselect a from t where x=1";
        editor.Select("-- keep\nselect 1;\n".Length, "select a from t where x=1".Length);
        window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Shift | RawInputModifiers.Alt);
        editor.Text.ReplaceLineEndings("\n").Should().Be("-- keep\nselect 1;\nSELECT\n    a\nFROM\n    t\nWHERE\n    x = 1", "only the selection is formatted");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Ctrl_R_opens_find_and_replace()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var (window, editor, _) = await OpenConsoleEditorAsync(environment);
        editor.Text = "select * from orders o join orders p on p.order_id = o.order_id";
        editor.TextArea.Focus();

        window.KeyPressQwerty(PhysicalKey.R, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();

        editor.SearchPanel.IsOpened.Should().BeTrue();
        editor.SearchPanel.IsReplaceMode.Should().BeTrue();
        editor.SearchPanel.SearchPattern = "orders";
        editor.SearchPanel.ReplacePattern = "bookings";
        editor.SearchPanel.ReplaceAll();
        editor.Text.Should().Be("select * from bookings o join bookings p on p.order_id = o.order_id");
        SaveFrame(window, "editor-find-replace.png");
        window.Close();
    }

    private static async Task<(MainWindow Window, TextEditor Editor, QueryEditorView View)> OpenConsoleEditorAsync(TestEnvironment environment)
    {
        var (window, viewModel) = await ShowMainWindowAsync(environment);
        viewModel.Explorer.SelectedNode = await ExpandToDatabaseAsync(viewModel);
        viewModel.OpenConsoleCommand.Execute(null);
        await viewModel.SelectedConsole!.DatabasesLoaded;
        Dispatcher.UIThread.RunJobs();
        return (window, window.GetVisualDescendants().OfType<TextEditor>().Single(), window.GetVisualDescendants().OfType<QueryEditorView>().Single());
    }

    [AvaloniaFact]
    public async Task The_restore_dialog_detects_the_dump_suggests_a_name_and_says_how_to_get_a_missing_tool()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var services = await CreateServicesAsync(environment);
        var dump = Path.Combine(environment.Directory, "sales.2026-12-03.sql");
        await File.WriteAllTextAsync(dump, "CREATE TABLE t (id int);");
        var postgres = new ConnectionProfile { Name = "Reporting", Platform = DatabasePlatformKind.PostgreSql, Authentication = AuthenticationKind.Password, Host = "pg01" };

        var restore = new RestoreDialogViewModel(services, new FakeDialogService(), postgres, findTool: _ => null) { FilePath = dump };

        restore.Format.Should().Be(Core.Restore.DumpFormat.PostgreSqlPlain);
        restore.TargetDatabase.Should().Be("sales_2026_12_03");
        restore.OffersStopOnError.Should().BeTrue();
        restore.ToolMissing.Should().BeTrue();
        restore.ToolHint.Should().Contain("psql was not found");
        restore.ShowInstructions.Should().BeTrue("the instructions open when the tool is missing");
        restore.InstallTitle.Should().Be("How to install psql and pg_restore");
        restore.InstallInstructions.Should().Contain("    winget install --interactive PostgreSQL.PostgreSQL.18")
            .And.Contain("Command Line Tools").And.NotContain("```").And.NotContain("## MySQL");
        restore.RestoreCommand.CanExecute(null).Should().BeFalse("there is no tool to run");

        restore.TargetDatabase = "my_copy";
        restore.FilePath = Path.Combine(environment.Directory, "missing.sql");
        restore.FilePath = dump;
        restore.TargetDatabase.Should().Be("my_copy", "a name the user typed is kept");

        var azure = new ConnectionProfile { Name = "Azure", Platform = DatabasePlatformKind.SqlServer, Authentication = AuthenticationKind.EntraInteractive, Host = "x.database.windows.net" };
        new RestoreDialogViewModel(services, new FakeDialogService(), azure).IsAzureSql.Should().BeTrue();

        var window = new RestoreWindow { DataContext = restore };
        window.Show();
        SaveFrame(window, "restore-dialog.png");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Generate_DDL_opens_the_table_and_its_indexes_in_a_new_console()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        await using (var connection = await environment.Connections.OpenAsync(environment.SampleProfile, "main", CancellationToken.None))
        await using (var create = connection.CreateCommand())
        {
            create.CommandText = "CREATE INDEX ix_orders_customer ON orders (customer_id)";
            await create.ExecuteNonQueryAsync();
        }

        var (window, viewModel) = await ShowMainWindowAsync(environment);
        var database = await ExpandToDatabaseAsync(viewModel);
        database.IsExpanded = true;
        await WaitUntil(() => Objects(database).Count == 3);
        viewModel.Explorer.SelectedNode = Objects(database).Single(node => node.Name == "orders");

        viewModel.GenerateDdlCommand.CanExecute(null).Should().BeTrue();
        await viewModel.GenerateDdlCommand.ExecuteAsync(null);

        var console = viewModel.SelectedConsole!;
        console.Header.Should().Be("orders [Sample]");
        console.Document.Text.ReplaceLineEndings("\n").Should().Be(
            "CREATE TABLE orders (order_id INTEGER PRIMARY KEY, customer_id INTEGER NOT NULL, total REAL NOT NULL, note TEXT NULL);\n\n" +
            "CREATE INDEX ix_orders_customer ON orders (customer_id);");
        window.Close();
    }

    private static async Task AddDetailTablesAsync(TestEnvironment environment)
    {
        await using var connection = await environment.Connections.OpenAsync(environment.SampleProfile, "main", CancellationToken.None);
        await using var create = connection.CreateCommand();
        create.CommandText =
            """
            CREATE TABLE parcel (
                parcel_id INTEGER PRIMARY KEY, code TEXT NOT NULL UNIQUE, weight REAL DEFAULT 1.5,
                customer_id INTEGER REFERENCES customer (customer_id) ON DELETE CASCADE);
            CREATE INDEX ix_parcel_weight ON parcel (weight DESC, code);
            """;
        await create.ExecuteNonQueryAsync();
    }

    [AvaloniaFact]
    public async Task A_table_shows_folders_for_its_indexes_and_keys_before_its_columns()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        await AddDetailTablesAsync(environment);
        var (window, viewModel) = await ShowMainWindowAsync(environment);
        var database = await ExpandToDatabaseAsync(viewModel);
        database.IsExpanded = true;
        await WaitUntil(() => Objects(database).Count == 4);
        var parcel = Objects(database).Single(node => node.Name == "parcel");

        parcel.IsExpanded = true;

        parcel.Children.Select(node => (node.Name, node.Kind)).Should().Equal(
            ("Indexes", ExplorerNodeKind.TableItemGroup),
            ("Keys", ExplorerNodeKind.TableItemGroup),
            ("parcel_id", ExplorerNodeKind.Column),
            ("code", ExplorerNodeKind.Column),
            ("weight", ExplorerNodeKind.Column),
            ("customer_id", ExplorerNodeKind.Column));
        parcel.Children[0].IsExpanded = true;
        parcel.Children[1].IsExpanded = true;
        parcel.Children[0].Children.Select(node => (node.Name, node.Badge)).Should().Contain(("ix_parcel_weight", "index (weight DESC, code)"));
        parcel.Children[1].Children.Select(node => node.Badge).Should().Equal(
            "primary key (parcel_id)", "unique key (code)", "foreign key (customer_id)");
        parcel.Children[1].Children[2].ToolTip.Should().Be("foreign key (customer_id) references customer (customer_id) on delete cascade");
        SaveFrame(window, "main-window-table-items.png");

        // The folders and what is in them stay open across a refresh, and visible under a filter.
        await database.RefreshAsync();
        parcel = Objects(database).Single(node => node.Name == "parcel");
        parcel.Children[0].IsExpanded.Should().BeTrue();
        viewModel.Explorer.FilterText = "parcel";
        await viewModel.Explorer.FilterApplied;
        parcel.SelfAndLoadedDescendants().Should().OnlyContain(node => node.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Alt_F1_describes_the_highlighted_table_and_shows_the_source_of_a_view()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var (window, viewModel) = await ShowMainWindowAsync(environment);
        viewModel.Explorer.SelectedNode = await ExpandToDatabaseAsync(viewModel);
        viewModel.OpenConsoleCommand.Execute(null);
        var document = viewModel.SelectedConsole!;
        await document.DatabasesLoaded;
        Dispatcher.UIThread.RunJobs();

        // Cache the schema first, so finding the new table needs the one re-read.
        (await document.GetCompletionSchemaAsync())!.Objects.Should().HaveCount(3);
        await AddDetailTablesAsync(environment);
        var editor = window.GetVisualDescendants().OfType<TextEditor>().Single();
        editor.Text = "select * from PARCEL p join order_summary s on 1 = 1 join customer c on 1 = 1";
        editor.TextArea.Focus();
        editor.Select(editor.Text.IndexOf("PARCEL", StringComparison.Ordinal), 6);
        window.KeyPressQwerty(PhysicalKey.F1, RawInputModifiers.Alt);
        await WaitUntil(() => !document.IsExecuting);

        document.IsHelpOpen.Should().BeFalse("plain F1 opens help, not Alt+F1");
        document.OutputTabs.Skip(1).Select(tab => tab.Header).Should().Equal("Columns (4)", "Indexes (2)", "Keys (3)", "Referenced by (0)");
        document.SelectedOutputTab.Should().Be(document.OutputTabs[1]);
        var columns = ((ResultTabViewModel)document.OutputTabs[1]).Result;
        columns.GetRow(2).Should().Equal("weight", "REAL", "yes", "1.5", "", "");
        ((ResultTabViewModel)document.OutputTabs[3]).Result.GetRow(2).Should().Equal(
            "parcel#0", "foreign key", "customer_id", "references customer (customer_id) on delete cascade");
        SaveFrame(window, "main-window-describe-table.png");

        // With nothing highlighted, the name at the caret counts.
        async Task DescribeAt(string text)
        {
            editor.SelectionLength = 0;
            editor.CaretOffset = editor.Text.IndexOf(text, StringComparison.Ordinal) + 2;
            window.KeyPressQwerty(PhysicalKey.F1, RawInputModifiers.Alt);
            await WaitUntil(() => !document.IsExecuting);
        }

        await DescribeAt("customer c");
        document.OutputTabs[^1].Header.Should().Be("Referenced by (1)");

        await DescribeAt("order_summary");
        document.OutputTabs.Skip(1).Select(tab => tab.Header).Should().Equal("Columns (2)", "Definition");
        document.OutputTabs[2].Should().BeOfType<DefinitionTabViewModel>().Which.Document.Text.Should().StartWith("CREATE VIEW order_summary");
        document.SelectedOutputTab = document.OutputTabs[2];
        SaveFrame(window, "main-window-describe-view.png");

        await DescribeAt("select");
        document.SelectedOutputTab.Should().Be(document.Messages);
        document.Messages.Messages[^1].Text.Should().Be("No table, view, procedure or function named select was found in main.");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Connections_export_without_secrets_and_import_into_another_machine()
    {
        await using var source = await TestEnvironment.CreateAsync(orderRows: 1);
        var file = Path.Combine(source.Directory, "dataui-connections.json");
        var server = new ConnectionProfile
        {
            Name = "Reporting", Folder = "Cloud", Platform = DatabasePlatformKind.PostgreSql, Authentication = AuthenticationKind.Password,
            Host = "pg.example.test", Username = "reader",
        };
        var (sourceWindow, sourceModel) = await ShowMainWindowAsync(source, new FakeDialogService { SavePath = file }, server);
        await source.Secrets.SetAsync(Core.Storage.SecretKeys.Password(server.Id), "not-a-real-password");

        await sourceModel.ExportConnectionsCommand.ExecuteAsync(null);
        sourceWindow.Close();
        sourceModel.StatusText.Should().Be($"Exported 2 connections to {file}. Passwords are not included.");
        (await File.ReadAllTextAsync(file)).Should().Contain("\"format\": \"dataui-connections\"").And.Contain("pg.example.test").And.NotContain("not-a-real-password");

        await using var target = await TestEnvironment.CreateAsync(orderRows: 1);
        var services = await CreateServicesAsync(target);
        var viewModel = new MainWindowViewModel(services, new FakeDialogService { OpenPath = file });
        await viewModel.InitialiseAsync();
        viewModel.Explorer.Connections.Should().BeEmpty();

        await viewModel.ImportConnectionsCommand.ExecuteAsync(null);
        await viewModel.ImportConnectionsCommand.ExecuteAsync(null);

        viewModel.Explorer.Connections.Select(profile => profile.Name).Should().BeEquivalentTo(["Sample", "Reporting"]);
        viewModel.Explorer.Connections.Single(profile => profile.Name == "Reporting").Should().Be(server);
        viewModel.StatusText.Should().Be("Imported 2 connections (0 new, 2 updated). Passwords are asked for on first use.", "importing again updates rather than duplicates");

        await File.WriteAllTextAsync(file, "{\"something\": \"else\"}");
        await viewModel.ImportConnectionsCommand.ExecuteAsync(null);
        viewModel.StatusText.Should().Be("Could not import dataui-connections.json: This is not a DataUi connections file.");
    }

    [AvaloniaFact]
    public async Task Restore_is_offered_on_server_connections_but_not_SQLite()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var (window, viewModel) = await ShowMainWindowAsync(environment,
            new ConnectionProfile { Name = "Server", Platform = DatabasePlatformKind.SqlServer, Authentication = AuthenticationKind.Password, Host = "sql01" });

        viewModel.Explorer.SelectedNode = viewModel.Explorer.Nodes.OfType<ConnectionNodeViewModel>().Single(node => node.Name == "Server");
        viewModel.RestoreDatabaseCommand.CanExecute(null).Should().BeTrue();
        viewModel.Explorer.SelectedNode = await ExpandToDatabaseAsync(viewModel);
        viewModel.RestoreDatabaseCommand.CanExecute(null).Should().BeFalse("SQLite files are copied, not restored");
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_messages_tab_clear_button_removes_every_message()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var (window, viewModel) = await ShowMainWindowAsync(environment);
        viewModel.Explorer.SelectedNode = await ExpandToDatabaseAsync(viewModel);
        viewModel.OpenConsoleCommand.Execute(null);
        var document = viewModel.SelectedConsole!;
        await document.DatabasesLoaded;
        document.ExecuteCommand.Execute("select 1");
        await WaitUntil(() => !document.IsExecuting);
        document.SelectedOutputTab = document.Messages;
        Dispatcher.UIThread.RunJobs();
        document.Messages.Messages.Should().NotBeEmpty();

        var clear = window.GetVisualDescendants().OfType<Button>().Single(button => ToolTip.GetTip(button) as string == "Clear messages");
        clear.Command!.Execute(clear.CommandParameter);

        document.Messages.Messages.Should().BeEmpty();
        window.Close();
    }

    [AvaloniaFact]
    public async Task Console_runs_against_the_selected_database_with_the_default_500_row_limit()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1_000);
        var (window, viewModel) = await ShowMainWindowAsync(environment);
        var database = await ExpandToDatabaseAsync(viewModel);
        viewModel.Explorer.SelectedNode = database;

        viewModel.OpenConsoleCommand.Execute(null);
        var document = viewModel.SelectedConsole!;
        await document.DatabasesLoaded;
        Dispatcher.UIThread.RunJobs();
        document.Connection.Name.Should().Be("Sample");
        document.SelectedDatabase.Should().Be("main");

        var editor = window.GetVisualDescendants().OfType<TextEditor>().Single();
        editor.Text = "select * from orders";
        editor.TextArea.Focus().Should().BeTrue();
        editor.Select(0, editor.Text.Length);
        window.KeyPressQwerty(PhysicalKey.X, RawInputModifiers.Alt);
        await WaitUntil(() => document.OutputTabs.Count == 2 && !document.IsExecuting);

        var result = document.OutputTabs[1].Should().BeOfType<ResultTabViewModel>().Subject;
        result.Header.Should().Be("Result 1 (500+)");
        document.SelectedOutputTab.Should().Be(result);
        window.GetVisualDescendants().OfType<ResultGrid>().Single().ColumnCount.Should().Be(4);
        SaveFrame(window, "main-window-results.png");

        // The first character typed after Alt+X must reach the editor.
        editor.TextArea.Focus();
        editor.SelectionLength = 0;
        editor.CaretOffset = editor.Text.Length;
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyTextInput(" ");
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        editor.Text.Should().Be("select * from orders ");

        document.SelectedRowLimit = RowLimitOption.All[^1];
        document.ExecuteCommand.Execute("select * from orders");
        await WaitUntil(() => !document.IsExecuting && document.OutputTabs.Count == 2 && document.OutputTabs[1] != result);
        ((ResultTabViewModel)document.OutputTabs[1]).Result.RowCount.Should().Be(1_000);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Connection_editor_validates_and_saves_into_a_normalised_folder()
    {
        await using var environment = await TestEnvironment.CreateAsync(orderRows: 1);
        var services = await CreateServicesAsync(environment);
        var editor = new ConnectionEditorViewModel(services, []);

        editor.SelectedPlatform = services.Platforms.Get(DatabasePlatformKind.MySql);
        editor.Name = "Reporting";
        editor.Folder = " Cloud / MySQL / ";
        editor.Host = "mysql.example.test";
        await editor.SaveCommand.ExecuteAsync(null);
        editor.StatusText.Should().Be("Enter the username.");

        editor.Username = "reader";
        editor.Password = "not-a-real-password";
        await editor.SaveCommand.ExecuteAsync(null);

        var saved = (await services.Store.GetConnectionsAsync()).Should().ContainSingle().Subject;
        saved.Folder.Should().Be("Cloud/MySQL");
        saved.Authentication.Should().Be(AuthenticationKind.Password);
        (await environment.Secrets.GetAsync(Core.Storage.SecretKeys.Password(saved.Id))).Should().BeNull(
            "an in-memory secret store is not persistent, so the password stays in the session only");
    }

    private static async Task<AppServices> CreateServicesAsync(TestEnvironment environment) =>
        await AppServices.CreateAsync(environment.Directory, environment.Secrets, new FakeDialogService());

    private static Task<(MainWindow Window, MainWindowViewModel ViewModel)> ShowMainWindowAsync(
        TestEnvironment environment, params ConnectionProfile[] otherConnections) =>
        ShowMainWindowAsync(environment, new FakeDialogService(), otherConnections);

    private static async Task<(MainWindow Window, MainWindowViewModel ViewModel)> ShowMainWindowAsync(
        TestEnvironment environment, FakeDialogService dialogs, params ConnectionProfile[] otherConnections)
    {
        var services = await CreateServicesAsync(environment);
        await services.Store.SaveConnectionAsync(environment.SampleProfile);
        foreach (var profile in otherConnections)
        {
            await services.Store.SaveConnectionAsync(profile);
        }

        var viewModel = new MainWindowViewModel(services, dialogs);
        var window = new MainWindow { DataContext = viewModel, Width = 1400, Height = 850 };
        window.Show();
        await viewModel.InitialiseAsync();
        Dispatcher.UIThread.RunJobs();
        return (window, viewModel);
    }

    private static async Task<ExplorerNodeViewModel> ExpandToDatabaseAsync(MainWindowViewModel viewModel)
    {
        var connection = viewModel.Explorer.Nodes[0].Children[0].Children[0];
        connection.IsExpanded = true;
        await WaitUntil(() => connection.Children is [DatabaseNodeViewModel]);
        return connection.Children[0];
    }

    // Objects sit in per-kind folders under a database; expanding a folder loads it at once.
    private static List<ExplorerNodeViewModel> Objects(ExplorerNodeViewModel database)
    {
        foreach (var group in database.Children.OfType<ObjectGroupNodeViewModel>().ToList())
        {
            group.IsExpanded = true;
        }

        return database.Children.OfType<ObjectGroupNodeViewModel>().SelectMany(group => group.Children).ToList();
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition was not met within 10 seconds.");
            }

            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }
    }

    // Writes a rendered frame next to the test binaries for visual review of layout changes.
    private static void SaveFrame(Window window, string fileName)
    {
        Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(AppContext.BaseDirectory, fileName), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private sealed class FakeDialogService : IDialogService
    {
        public async Task<bool> EditConnectionAsync(ConnectionEditorViewModel editor)
        {
            await editor.SaveCommand.ExecuteAsync(null);
            return editor.Saved is not null;
        }

        public List<string> Confirmations { get; } = [];

        public bool ConfirmResult { get; set; } = true;

        public Task<bool> ConfirmAsync(string title, string message, string confirmText)
        {
            Confirmations.Add(message);
            return Task.FromResult(ConfirmResult);
        }

        public Func<HistorySearchViewModel, Task<string?>> PickFromHistory { get; set; } = _ => Task.FromResult<string?>(null);

        public Task<string?> PickFromHistoryAsync(HistorySearchViewModel search) => PickFromHistory(search);

        public string? ImageSavePath { get; set; }

        public List<object> Clipboard { get; } = [];

        public Task<string?> PickImageSavePathAsync(string suggestedFileName)
        {
            SuggestedImageName = suggestedFileName;
            return Task.FromResult(ImageSavePath);
        }

        public string? SuggestedImageName { get; private set; }

        public Task CopyImageAsync(Avalonia.Media.Imaging.Bitmap image)
        {
            Clipboard.Add(image.PixelSize);
            return Task.CompletedTask;
        }

        public Func<ExportDialogViewModel, bool> ShowExport { get; set; } = _ => false;

        public Task<bool> ShowExportAsync(ExportDialogViewModel options) => Task.FromResult(ShowExport(options));

        public string? SavePath { get; set; }

        public Task<string?> PickSavePathAsync(string title, string suggestedFileName, string typeName, string extension) => Task.FromResult(SavePath);

        public Func<RestoreDialogViewModel, bool> ShowRestore { get; set; } = _ => false;

        public Task<bool> ShowRestoreAsync(RestoreDialogViewModel restore) => Task.FromResult(ShowRestore(restore));

        public string? OpenPath { get; set; }

        public Task<string?> PickOpenFileAsync(string title, string typeName, IReadOnlyList<string> patterns) => Task.FromResult(OpenPath);

        public Task CopyTextAsync(string text)
        {
            Clipboard.Add(text);
            return Task.CompletedTask;
        }

        public Task<string?> PromptAsync(ConnectionProfile profile, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    }
}
