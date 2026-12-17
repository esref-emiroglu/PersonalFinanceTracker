using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WpfUiTestCollection : ICollectionFixture<WpfApplicationFixture>
{
    public const string Name = "WPF UI";
}

/// <summary>
/// WPF permits one Application instance per AppDomain. UI integration tests share
/// one STA dispatcher and one application instead of racing to create their own.
/// </summary>
public sealed class WpfApplicationFixture : IDisposable
{
    private readonly Thread _thread;
    private readonly TaskCompletionSource<(App Application, Dispatcher Dispatcher)> _ready =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly App _application;
    private readonly Dispatcher _dispatcher;
    private bool _disposed;

    public WpfApplicationFixture()
    {
        _thread = new Thread(() =>
        {
            try
            {
                var application = new App();
                application.InitializeComponent();
                application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                _ready.TrySetResult((application, Dispatcher.CurrentDispatcher));
                Dispatcher.Run();
            }
            catch (Exception exception)
            {
                _ready.TrySetException(exception);
            }
        })
        {
            IsBackground = true,
            Name = "PersonalFinanceTracker WPF test dispatcher"
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();

        if (!_ready.Task.Wait(TimeSpan.FromSeconds(15)))
            throw new TimeoutException("WPF test dispatcher 15 saniye içinde başlatılamadı.");

        (_application, _dispatcher) = _ready.Task.GetAwaiter().GetResult();
    }

    public void Invoke(Action action)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _dispatcher.Invoke(action);
    }

    public T Invoke<T>(Func<T> action)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _dispatcher.Invoke(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _dispatcher.Invoke(() =>
        {
            foreach (Window window in _application.Windows.Cast<Window>().ToArray())
                window.Close();
            _application.Shutdown();
            _dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
        });

        if (!_thread.Join(TimeSpan.FromSeconds(10)))
            throw new TimeoutException("WPF test dispatcher düzgün şekilde kapanmadı.");
    }
}
