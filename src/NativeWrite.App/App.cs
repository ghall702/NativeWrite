using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;
using NativeWrite.App.Shell;

namespace NativeWrite.App;

/// <summary>
/// Code-only WinUI 3 application. Implements IXamlMetadataProvider so the framework can
/// resolve built-in control types without generated XAML type info.
/// </summary>
public sealed class App : Application, IXamlMetadataProvider
{
    private readonly XamlControlsXamlMetaDataProvider _provider = new();
    private readonly LaunchRequest _launch;
    private MainWindow? _window;

    public App(LaunchRequest launch)
    {
        _launch = launch;
        UnhandledException += (_, e) =>
        {
            Services.Log.Error("Unhandled exception", e.Exception);
            e.Handled = Services.CrashGuard.TryRecover(e.Exception);
        };
    }

    public static new App Current => (App)Application.Current;
    public MainWindow? Window => _window;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Resources.MergedDictionaries.Add(new XamlControlsResources());
        Theme.Install(Resources);
        AppServices.Initialize();
        _window = new MainWindow(_launch);
        _window.Activate();
    }

    public IXamlType GetXamlType(Type type) => _provider.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => _provider.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => _provider.GetXmlnsDefinitions();
}
