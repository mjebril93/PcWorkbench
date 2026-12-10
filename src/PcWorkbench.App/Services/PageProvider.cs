using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui.Abstractions;

namespace PcWorkbench.App.Services;

/// <summary>Lets the WPF-UI NavigationView resolve pages from the DI container.</summary>
public sealed class PageProvider(IServiceProvider services) : INavigationViewPageProvider
{
    public object? GetPage(Type pageType) => services.GetService(pageType);
}
