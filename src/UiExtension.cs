using System.Windows.Markup;

namespace iFerry.Localization;

public sealed class UiExtension(int id) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => L.Xaml(id);
}
