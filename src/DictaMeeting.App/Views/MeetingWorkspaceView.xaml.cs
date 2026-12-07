using System.Windows;
using System.Windows.Controls;
using DictaMeeting.App.ViewModels;

namespace DictaMeeting.App.Views;

public partial class MeetingWorkspaceView : UserControl
{
    private MainViewModel? ViewModel => DataContext as MainViewModel;
    private bool _isUserDraggingSlider;
    private static bool IsChildOf<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element != null)
        {
            if (element is T)
                return true;
            if (element is System.Windows.Media.Visual || element is System.Windows.Media.Media3D.Visual3D)
                element = System.Windows.Media.VisualTreeHelper.GetParent(element);
            else
                element = System.Windows.LogicalTreeHelper.GetParent(element);
        }
        return false;
    }

    public MeetingWorkspaceView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel oldVm) oldVm.RequestScrollToSegment -= OnRequestScrollToSegment;
            if (e.NewValue is MainViewModel newVm) newVm.RequestScrollToSegment += OnRequestScrollToSegment;
        };
        InitializePanels();
    }

    private void AudioProgressSlider_PreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ChangedButton != System.Windows.Input.MouseButton.Left)
            return;

        if (sender is System.Windows.Controls.Slider slider)
        {
            _isUserDraggingSlider = true;
            if (ViewModel != null)
            {
                ViewModel.IsUserSeekingAudio = true;
            }

            // Si el usuario hace clic sobre el Thumb (cursor), mantenemos el comportamiento actual de arrastrar el cursor
            bool isOverThumb = IsChildOf<System.Windows.Controls.Primitives.Thumb>(e.OriginalSource as DependencyObject);

            if (!isOverThumb)
            {
                // Clic en cualquier punto de la barra: calcular posición proporcional y saltar inmediatamente a ese tiempo
                var point = e.GetPosition(slider);
                double width = slider.ActualWidth;
                if (width > 0 && slider.Maximum > slider.Minimum)
                {
                    double ratio = Math.Clamp(point.X / width, 0.0, 1.0);
                    double targetSeconds = slider.Minimum + ratio * (slider.Maximum - slider.Minimum);
                    slider.Value = targetSeconds;
                    ViewModel?.OnAudioSliderSeek(targetSeconds);
                }

                slider.CaptureMouse();
                e.Handled = true;
            }
        }
    }

    private void AudioProgressSlider_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is System.Windows.Controls.Slider slider && slider.IsMouseCaptured && e.LeftButton == System.Windows.Input.MouseButtonState.Pressed)
        {
            var point = e.GetPosition(slider);
            double width = slider.ActualWidth;
            if (width > 0 && slider.Maximum > slider.Minimum)
            {
                double ratio = Math.Clamp(point.X / width, 0.0, 1.0);
                double targetSeconds = slider.Minimum + ratio * (slider.Maximum - slider.Minimum);
                slider.Value = targetSeconds;
                ViewModel?.OnAudioSliderSeek(targetSeconds);
            }
        }
    }

    private void AudioProgressSlider_PreviewMouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _isUserDraggingSlider = false;
        if (ViewModel != null)
        {
            ViewModel.IsUserSeekingAudio = false;
        }

        if (sender is System.Windows.Controls.Slider slider)
        {
            if (slider.IsMouseCaptured)
            {
                slider.ReleaseMouseCapture();
            }
            ViewModel?.OnAudioSliderSeek(slider.Value);
        }
    }

    private void AudioProgressSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isUserDraggingSlider && sender is System.Windows.Controls.Slider slider)
        {
            ViewModel?.OnAudioSliderSeek(slider.Value);
        }
    }

    private void EditMeetingTitleButton_Click(object sender, RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            MeetingTitleEditBox.Focus();
            MeetingTitleEditBox.SelectAll();
        }), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void ExportActiveTranscriptButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.ContextMenu != null)
        {
            element.ContextMenu.PlacementTarget = element;
            element.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            element.ContextMenu.IsOpen = true;
        }
    }

    private void MeetingTitleEditBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                vm.FinishEditMeetingTitleCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == System.Windows.Input.Key.Escape)
            {
                vm.CancelEditMeetingTitleCommand.Execute(null);
                e.Handled = true;
            }
        }
    }

    private void MeetingTitleEditBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.IsEditingMeetingTitle)
        {
            vm.FinishEditMeetingTitleCommand.Execute(null);
        }
    }

    private void NewRealParticipantTextBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter && DataContext is MainViewModel vm)
        {
            vm.AddRealParticipantCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void SpeakerCard_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject depObj &&
            (IsChildOf<System.Windows.Controls.ComboBox>(depObj) ||
             IsChildOf<System.Windows.Controls.Primitives.Popup>(depObj) ||
             IsChildOf<System.Windows.Controls.ComboBoxItem>(depObj)))
        {
            return;
        }

        if (sender is FrameworkElement element && element.DataContext is SpeakerViewModel speaker)
        {
            ViewModel?.NavigateToFirstSpeakerUtterance(speaker);
        }
    }

    private void TitleTextBlock_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.CanEditMeetingTitle)
        {
            vm.StartEditMeetingTitleCommand.Execute(null);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                MeetingTitleEditBox.Focus();
                MeetingTitleEditBox.SelectAll();
            }), System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private void TranscriptCard_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is TranscriptSegmentViewModel segment)
        {
            ViewModel?.OnTranscriptSegmentClicked(segment);
        }
    }

    private void OnRequestScrollToSegment(object? sender, TranscriptSegmentViewModel segment)
    {
        if (segment == null || TranscriptScrollViewer == null || TranscriptItemsControl == null)
            return;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            ScrollSegmentIntoView(segment, 0);
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void ScrollSegmentIntoView(TranscriptSegmentViewModel segment, int retryCount)
    {
        if (segment == null || TranscriptScrollViewer == null || TranscriptItemsControl == null)
            return;

        try
        {
            var container = TranscriptItemsControl.ItemContainerGenerator.ContainerFromItem(segment) as FrameworkElement;
            if (container == null && ViewModel != null)
            {
                int idx = ViewModel.TranscriptSegments.IndexOf(segment);
                if (idx >= 0)
                {
                    container = TranscriptItemsControl.ItemContainerGenerator.ContainerFromIndex(idx) as FrameworkElement;
                }
            }

            if (container != null)
            {
                var transform = container.TransformToAncestor(TranscriptScrollViewer);
                var point = transform.Transform(new Point(0, 0));
                double containerTop = point.Y;
                double containerBottom = containerTop + container.ActualHeight;
                double viewportHeight = TranscriptScrollViewer.ViewportHeight;

                // If not comfortably visible within viewport margins, scroll smoothly into view
                if (containerTop < 10 || containerBottom > viewportHeight - 10)
                {
                    double currentOffset = TranscriptScrollViewer.VerticalOffset;
                    double targetOffset = currentOffset + containerTop - (viewportHeight * 0.25);
                    if (targetOffset < 0) targetOffset = 0;
                    if (targetOffset > TranscriptScrollViewer.ScrollableHeight) targetOffset = TranscriptScrollViewer.ScrollableHeight;

                    TranscriptScrollViewer.ScrollToVerticalOffset(targetOffset);
                }
            }
            else if (retryCount < 2 && ViewModel != null && ViewModel.TranscriptSegments.Count > 0)
            {
                int index = ViewModel.TranscriptSegments.IndexOf(segment);
                if (index >= 0)
                {
                    double estimatedOffset = ((double)index / ViewModel.TranscriptSegments.Count) * TranscriptScrollViewer.ScrollableHeight;
                    TranscriptScrollViewer.ScrollToVerticalOffset(estimatedOffset);
                    TranscriptScrollViewer.UpdateLayout();

                    // Reintento tras actualizar el layout para elementos virtualizados
                    Dispatcher.BeginInvoke(new Action(() => ScrollSegmentIntoView(segment, retryCount + 1)),
                        System.Windows.Threading.DispatcherPriority.Loaded);
                }
            }
        }
        catch
        {
            // Non-critical UI helper, suppress layout measure exceptions
        }
    }
}
