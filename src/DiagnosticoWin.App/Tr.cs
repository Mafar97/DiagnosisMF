using System;
using System.Windows.Markup;
using DiagnosticoWin.Core.Localization;

namespace DiagnosticoWin.App;

/// <summary>Uso no XAML: Text="{local:Tr 'Texto em português'}". Devolve o texto no idioma escolhido.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension : MarkupExtension
{
    public TrExtension() { }
    public TrExtension(string text) => Text = text;
    public string Text { get; set; } = "";
    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Text);
}
