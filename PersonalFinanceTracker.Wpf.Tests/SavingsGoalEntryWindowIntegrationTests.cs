using System.Reflection;
using System.Runtime.ExceptionServices;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using PersonalFinanceTracker.Wpf;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

[Collection(WpfUiTestCollection.Name)]
public sealed class SavingsGoalEntryWindowIntegrationTests(WpfApplicationFixture wpf)
{
    [TestCopyIntegrationFact]
    public void SavingsGoalEntryWindow_OpensAndCancels_AndGoalCrudWorksOnMigrationCopy()
    {
        var root = Environment.GetEnvironmentVariable(FinanceDatabase.TestRootEnvironmentVariable)!;
        var databasePath = Environment.GetEnvironmentVariable(FinanceDatabase.TestPathEnvironmentVariable)!;
        var canonicalRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var canonicalPath = Path.GetFullPath(databasePath);
        Assert.StartsWith(canonicalRoot, canonicalPath, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(canonicalPath));
        Assert.False(string.Equals(canonicalPath, FinanceDatabase.DefaultPath, StringComparison.OrdinalIgnoreCase));

        Exception? failure = null;
        wpf.Invoke(() =>
        {
            MainWindow? mainWindow = null;
            var createdGoalId = 0;
            SavingsGoalWriteStore? goalStore = null;
            try
            {
                var database = FinanceDatabase.ForApplication();
                var workspaceStore = new WorkspaceStore(database);
                var catalog = workspaceStore.LoadCatalog();
                var business = catalog.Workspaces.SingleOrDefault(item => item.Type == WorkspaceType.Business);
                if (business is null)
                {
                    var businessId = workspaceStore.Create("Test İşletmesi", WorkspaceType.Business);
                    business = workspaceStore.FindById(businessId)!;
                }
                var personal = Assert.Single(catalog.Workspaces, item => item.Type == WorkspaceType.Personal);

                // Parse all create/edit dialog XAML against the application resource dictionaries.
                Window[] dialogSmokeWindows =
                [
                    new SavingsGoalEntryWindow(),
                    new SavingsGoalEntryWindow(new SavingsGoalWriteRecord(1, "Dialog smoke", 1000m, 100m)),
                    new BudgetEntryWindow(["Market"], 2026, 11),
                    new BudgetEntryWindow(["Market"], 2026, 11, new BudgetWriteRecord(1, "Market", 2026, 11, 500m)),
                    new TransactionEntryWindow(["Diğer"]),
                    new TransactionEntryWindow(["Diğer"], new FinanceTransaction(1, "Gelir", "Dialog smoke", 100m, "Diğer", new DateTime(2026, 11, 1))),
                    new WorkspaceEntryWindow(),
                    new WorkspaceEntryWindow(personal)
                ];
                Assert.Equal(8, dialogSmokeWindows.Length);
                foreach (var smokeWindow in dialogSmokeWindows)
                    smokeWindow.Close();

                mainWindow = new MainWindow();
                mainWindow.Show();
                var workspacePicker = Assert.IsType<ComboBox>(mainWindow.FindName("WorkspacePicker"));
                var pickerBusiness = Assert.Single(Assert.IsAssignableFrom<IEnumerable<WorkspaceRecord>>(workspacePicker.ItemsSource),
                    item => item.Id == business.Id);
                workspacePicker.SelectedItem = pickerBusiness;
                var savingsNav = Assert.IsType<Button>(mainWindow.FindName("SavingsGoalsNavButton"));
                savingsNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, savingsNav));
                var savingsPage = Assert.IsType<ContentControl>(mainWindow.FindName("SavingsGoalsPage"));
                var goalsView = Assert.IsType<SavingsGoalsView>(savingsPage.Content);

                var cancelled = false;
                Exception? timerFailure = null;
                var timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher.CurrentDispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(150)
                };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    var dialog = Application.Current.Windows.OfType<SavingsGoalEntryWindow>().SingleOrDefault();
                    if (dialog is null)
                    {
                        timerFailure = new InvalidOperationException("Birikim hedefi penceresi açılmadı.");
                        return;
                    }
                    if (!ReferenceEquals(dialog.Owner, mainWindow))
                    {
                        timerFailure = new InvalidOperationException("Birikim penceresi ana pencerenin sahipliğinde açılmadı.");
                        dialog.Close();
                        return;
                    }
                    cancelled = true;
                    dialog.DialogResult = false;
                };
                timer.Start();

                var openHandler = typeof(SavingsGoalsView).GetMethod("NewGoal_Click", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?? throw new MissingMethodException(nameof(SavingsGoalsView), "NewGoal_Click");
                try
                {
                    openHandler.Invoke(goalsView, [new Button(), new RoutedEventArgs()]);
                }
                catch (TargetInvocationException ex) when (ex.InnerException is not null)
                {
                    ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                    throw;
                }
                finally
                {
                    timer.Stop();
                }

                Assert.True(cancelled, "Dialog açıldıktan sonra Kaydetmeden kapatma tamamlanmalıydı.");
                Assert.Null(timerFailure);

                goalStore = new SavingsGoalWriteStore(database, business.Id);
                var reader = new ReadOnlyFinanceStore(database, business.Id);
                var marker = $"__goal-window-smoke-{Guid.NewGuid():N}";
                RunModal<SavingsGoalEntryWindow>(dialog =>
                {
                    Assert.Same(mainWindow, dialog.Owner);
                    Assert.IsType<TextBox>(dialog.FindName("NameBox")).Text = marker;
                    Assert.IsType<TextBox>(dialog.FindName("TargetBox")).Text = "1.250,50";
                    Assert.IsType<TextBox>(dialog.FindName("SavedBox")).Text = "100,00";
                    Click(dialog, "SaveButton");
                }, () => InvokeHandler(goalsView, "NewGoal_Click", new Button(), new RoutedEventArgs()));
                var addedGoal = Assert.Single(reader.LoadSavingsGoals(), item => item.Name == marker);
                createdGoalId = addedGoal.Id;
                Assert.Equal(1250.50m, addedGoal.Target);
                Assert.Equal(100m, addedGoal.Saved);
                Assert.Equal(SavingsGoalCalculator.Calculate(1250.50m, 100m).ProgressValue,
                    ReadProgressValue(goalsView, out var progressBindingMode), 4);
                Assert.Equal(BindingMode.OneWay, progressBindingMode);

                var itemList = Assert.IsType<ItemsControl>(goalsView.FindName("GoalList"));
                var editRow = Assert.Single(itemList.Items.Cast<object>());
                RunModal<SavingsGoalEntryWindow>(dialog =>
                {
                    Assert.Equal(marker, Assert.IsType<TextBox>(dialog.FindName("NameBox")).Text);
                    Assert.IsType<TextBox>(dialog.FindName("NameBox")).Text = marker + "-düzenlendi";
                    Assert.IsType<TextBox>(dialog.FindName("TargetBox")).Text = "1.500,00";
                    Assert.IsType<TextBox>(dialog.FindName("SavedBox")).Text = "250,00";
                    Click(dialog, "SaveButton");
                }, () => InvokeHandler(goalsView, "EditGoal_Click", new Button { Tag = editRow }, new RoutedEventArgs()));
                var updatedGoal = Assert.Single(reader.LoadSavingsGoals(), item => item.Id == createdGoalId);
                Assert.Equal(marker + "-düzenlendi", updatedGoal.Name);
                Assert.Equal(1500m, updatedGoal.Target);
                Assert.Equal(250m, updatedGoal.Saved);
                Assert.Equal(SavingsGoalCalculator.Calculate(1500m, 250m).ProgressValue,
                    ReadProgressValue(goalsView, out progressBindingMode), 4);
                Assert.Equal(BindingMode.OneWay, progressBindingMode);

                var deleteRow = Assert.Single(itemList.Items.Cast<object>());
                RunModal<SavingsGoalConfirmWindow>(dialog =>
                {
                    Assert.Equal(marker + "-düzenlendi", Assert.IsType<TextBlock>(dialog.FindName("GoalNameText")).Text);
                    Assert.Contains("1.500,00", Assert.IsType<TextBlock>(dialog.FindName("GoalAmountText")).Text,
                        StringComparison.Ordinal);
                    dialog.DialogResult = true;
                }, () => InvokeHandler(goalsView, "DeleteGoal_Click", new Button { Tag = deleteRow }, new RoutedEventArgs()));
                createdGoalId = 0;
                Assert.DoesNotContain(reader.LoadSavingsGoals(), item => item.Name.StartsWith(marker, StringComparison.Ordinal));
                Assert.Empty(Assert.IsType<ItemsControl>(goalsView.FindName("GoalList")).Items);
            }
            catch (Exception ex) { failure = new InvalidOperationException(FormatExceptionChain(ex), ex); }
            finally
            {
                if (createdGoalId > 0 && goalStore is not null)
                {
                    try { goalStore.Delete(createdGoalId); }
                    catch (Exception cleanupError) { failure ??= cleanupError; }
                }
                try { mainWindow?.Close(); }
                catch (Exception closeError) { failure ??= closeError; }
            }
        });
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static string FormatExceptionChain(Exception exception)
    {
        var lines = new List<string>();
        for (var current = exception; current is not null; current = current.InnerException!)
            lines.Add($"{current.GetType().FullName}: {current.Message}");
        return string.Join(Environment.NewLine + "Caused by: ", lines);
    }

    private static void RunModal<TWindow>(Action<TWindow> interact, Action open) where TWindow : Window
    {
        var completed = false;
        Exception? interactionError = null;
        var timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher.CurrentDispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var dialog = Application.Current.Windows.OfType<TWindow>().SingleOrDefault();
            if (dialog is null)
            {
                interactionError = new InvalidOperationException($"{typeof(TWindow).Name} penceresi açılmadı.");
                return;
            }
            try
            {
                interact(dialog);
                completed = true;
            }
            catch (Exception ex)
            {
                interactionError = ex;
                dialog.Close();
            }
        };
        timer.Start();
        try { open(); }
        finally { timer.Stop(); }
        if (interactionError is not null)
            ExceptionDispatchInfo.Capture(interactionError).Throw();
        Assert.True(completed, $"{typeof(TWindow).Name} penceresi ile etkileşim tamamlanmadı.");
    }

    private static void Click(Window window, string controlName)
    {
        var button = Assert.IsType<Button>(window.FindName(controlName));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
    }

    private static void InvokeHandler(object target, string methodName, params object[] args)
    {
        var method = target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(target.GetType().Name, methodName);
        try { method.Invoke(target, args); }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
                yield return match;
            foreach (var nested in FindVisualChildren<T>(child))
                yield return nested;
        }
    }

    private static double ReadProgressValue(SavingsGoalsView view, out BindingMode mode)
    {
        var items = Assert.IsType<ItemsControl>(view.FindName("GoalList"));
        var item = Assert.Single(items.Items.Cast<object>());
        var root = Assert.IsAssignableFrom<FrameworkElement>(items.ItemTemplate.LoadContent());
        root.DataContext = item;
        root.Measure(new Size(500, 500));
        root.Arrange(new Rect(0, 0, 500, 500));
        root.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.DataBind, new Action(() => { }));
        var progress = Assert.Single(FindVisualChildren<ProgressBar>(root));
        mode = BindingOperations.GetBinding(progress, RangeBase.ValueProperty)?.Mode ?? BindingMode.Default;
        return progress.Value;
    }
}
