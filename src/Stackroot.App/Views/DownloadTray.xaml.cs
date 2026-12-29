using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Stackroot.App.ViewModels;

namespace Stackroot.App.Views;

public partial class DownloadTray : UserControl
{
    public DownloadTray()
    {
        InitializeComponent();
        TrayPopup.Opened += (_, _) => UpdatePopupOffset();
        TrayPopup.Closed += (_, _) =>
        {
            if (DataContext is DownloadTrayViewModel vm && vm.IsOpen)
            {
                vm.IsOpen = false;
            }
        };
    }

    private void UpdatePopupOffset()
    {
        TrayPopup.HorizontalOffset = FlowDirection == FlowDirection.RightToLeft ? 324 : -324;
    }



    private void TrayButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)

    {

        if (DataContext is not DownloadTrayViewModel vm)

        {

            return;

        }



        if (vm.IsOpen)

        {

            vm.IsOpen = false;

            e.Handled = true;

        }

    }

}


