using System.Windows;
using System.Windows.Input;
using ShotVault.ViewModels;

namespace ShotVault.Views
{
    /// <summary>Modal picker for how to share a screenshot or clip.</summary>
    public partial class ShareDialog : Window
    {
        private readonly MainViewModel _vm;
        private readonly MediaCardViewModel _card;

        public ShareDialog(MainViewModel vm, MediaCardViewModel card)
        {
            InitializeComponent();
            _vm = vm;
            _card = card;
            DataContext = card;
        }

        private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left) DragMove();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            _vm.ShareCopyCommand.Execute(_card);
            Close();
        }

        private void Telegram_Click(object sender, RoutedEventArgs e)
        {
            _vm.ShareTelegramCommand.Execute(_card);
            Close();
        }

        private void Discord_Click(object sender, RoutedEventArgs e)
        {
            _vm.ShareDiscordCommand.Execute(_card);
            Close();
        }
    }
}
