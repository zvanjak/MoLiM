using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Molim.ViewModels;

namespace Molim.Desktop;

public partial class KeysWindow : Window
{
    private bool _closing;

    public KeysWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Theme.ColourTitleBar(this);
        DataContextChanged += (_, _) => Keys.Closed += (_, _) =>
        {
            if (!_closing)
                Close();
        };
        Loaded += (_, _) => MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        Closing += (_, _) =>
        {
            _closing = true;
            Keys.CloseCommand.Execute(null);
        };
    }

    private KeysViewModel Keys => (KeysViewModel)DataContext;
}

/// <summary>A PasswordBox cannot be bound by itself.</summary>
public static class EnteredKey
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(EnteredKey), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTextChanged));

    public static string? GetText(DependencyObject box) => (string?)box.GetValue(TextProperty);

    public static void SetText(DependencyObject box, string? value) => box.SetValue(TextProperty, value);

    private static void OnTextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var box = (PasswordBox)sender;
        box.PasswordChanged -= OnPasswordChanged;
        if (box.Password != (string?)e.NewValue)
            box.Password = (string?)e.NewValue ?? "";
        box.PasswordChanged += OnPasswordChanged;
    }

    private static void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        var box = (PasswordBox)sender;
        box.SetCurrentValue(TextProperty, box.Password);
        BindingOperations.GetBindingExpression(box, TextProperty)?.UpdateSource();
    }
}

/// <summary>DPAPI: only the same Windows user on the same computer can decrypt it.</summary>
internal sealed class UserProtector : IProtector
{
    // Only so that data of another program is not taken for ours. It must never change.
    private static readonly byte[] Purpose = "MoLiM API keys"u8.ToArray();

    public byte[] Protect(byte[] data) => ProtectedData.Protect(data, Purpose, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] data) => ProtectedData.Unprotect(data, Purpose, DataProtectionScope.CurrentUser);
}
