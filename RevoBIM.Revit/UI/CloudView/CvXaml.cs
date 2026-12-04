using System.Globalization;
using RevoBIM.Tools.CloudView;

namespace RevoBIM.UI.CloudView
{
    /// <summary>
    /// The Cloud View window layout (pcv_core.WINDOW_XAML, verbatim) and the bodies of the four windows. DynamicResource only;
    /// brushes are set in code from <see cref="CvCore.Palettes"/> under the same keys.
    /// </summary>
    public static class CvXaml
    {
        public static string Compose(string tool, string body, string footer, double width, double height)
        {
            return Window.Replace("__TITLE__", CvCore.Title(tool))
                         .Replace("__VERSION__", CvCore.Version(tool))
                         .Replace("__W__", ((int)width).ToString(CultureInfo.InvariantCulture))
                         .Replace("__H__", ((int)height).ToString(CultureInfo.InvariantCulture))
                         .Replace("__BODY__", body)
                         .Replace("__FOOTER__", footer);
        }

        private const string Primary =
            "Style=\"{DynamicResource RbButton}\" Background=\"{DynamicResource Green}\" Foreground=\"{DynamicResource OnAccent}\" FontWeight=\"SemiBold\"";

        public static string Button(string name, string label, bool primary = false, string tip = "")
        {
            string style = primary ? Primary : "Style=\"{DynamicResource RbButton}\"";
            string tipAttr = string.IsNullOrEmpty(tip) ? "" : " ToolTip=\"" + tip + "\"";
            return "<Button x:Name=\"" + name + "\" " + style + tipAttr + " Content=\"" + label + "\"/>";
        }

        public const string Window = """
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="__W__" Height="__H__" MinWidth="560" MinHeight="300"
        WindowStyle="None" AllowsTransparency="True" ResizeMode="NoResize"
        Background="Transparent" ShowInTaskbar="False"
        WindowStartupLocation="CenterScreen" FontFamily="Segoe UI" FontSize="12">
  <Window.Resources>
    <Style x:Key="RbButton" TargetType="Button">
      <Setter Property="Foreground" Value="{DynamicResource Text}"/>
      <Setter Property="Background" Value="{DynamicResource Btn}"/>
      <Setter Property="BorderBrush" Value="{DynamicResource Border}"/>
      <Setter Property="Padding" Value="12,5"/>
      <Setter Property="Margin" Value="4,0,0,0"/>
      <Setter Property="Cursor" Value="Hand"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="Button">
            <Border x:Name="Bd" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                    BorderThickness="1" CornerRadius="4" Padding="{TemplateBinding Padding}">
              <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True">
                <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource Blue}"/>
              </Trigger>
              <Trigger Property="IsEnabled" Value="False">
                <Setter TargetName="Bd" Property="Opacity" Value="0.45"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key="RbToggle" TargetType="RadioButton">
      <Setter Property="Foreground" Value="{DynamicResource Text}"/>
      <Setter Property="Margin" Value="0,0,4,0"/>
      <Setter Property="Cursor" Value="Hand"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="RadioButton">
            <Border x:Name="Bd" Background="{DynamicResource Btn}" BorderBrush="{DynamicResource Border}"
                    BorderThickness="1" CornerRadius="4" Padding="12,4">
              <ContentPresenter HorizontalAlignment="Center"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True">
                <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource Blue}"/>
              </Trigger>
              <Trigger Property="IsChecked" Value="True">
                <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Select}"/>
                <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource Blue}"/>
              </Trigger>
              <Trigger Property="IsEnabled" Value="False">
                <Setter TargetName="Bd" Property="Opacity" Value="0.45"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key="RbIcon" TargetType="Button">
      <Setter Property="Width" Value="32"/>
      <Setter Property="Height" Value="28"/>
      <Setter Property="Margin" Value="2,0,0,0"/>
      <Setter Property="Cursor" Value="Hand"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="Button">
            <Border x:Name="Bd" Background="Transparent" CornerRadius="4">
              <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True">
                <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Hover}"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key="RbClose" TargetType="Button">
      <Setter Property="Width" Value="32"/>
      <Setter Property="Height" Value="28"/>
      <Setter Property="Margin" Value="2,0,0,0"/>
      <Setter Property="Cursor" Value="Hand"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="Button">
            <Border x:Name="Bd" Background="Transparent" CornerRadius="4">
              <Path Data="M2,2 L12,12 M12,2 L2,12" Stroke="{DynamicResource Text}" StrokeThickness="1.6"
                    HorizontalAlignment="Center" VerticalAlignment="Center"/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True">
                <Setter TargetName="Bd" Property="Background" Value="{DynamicResource CloseHover}"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key="RbShrinkButton" TargetType="Button">
      <Setter Property="Width" Value="32"/>
      <Setter Property="Height" Value="28"/>
      <Setter Property="Margin" Value="2,0,0,0"/>
      <Setter Property="Cursor" Value="Hand"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="Button">
            <Border x:Name="Bd" Background="Transparent" CornerRadius="4">
              <Grid>
                <Path x:Name="Down" Data="M3,2 L8,7 L13,2 M2,11 L14,11" Stroke="{DynamicResource Text}"
                      StrokeThickness="1.6" Width="16" Height="13" HorizontalAlignment="Center" VerticalAlignment="Center"/>
                <Path x:Name="Up" Data="M3,9 L8,3 L13,9 M8,3 L8,13" Stroke="{DynamicResource Green}"
                      StrokeThickness="2" Width="16" Height="14" Visibility="Collapsed"
                      HorizontalAlignment="Center" VerticalAlignment="Center"/>
              </Grid>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True">
                <Setter TargetName="Bd" Property="Background" Value="{DynamicResource Hover}"/>
              </Trigger>
              <Trigger Property="Tag" Value="shrunk">
                <Setter TargetName="Down" Property="Visibility" Value="Collapsed"/>
                <Setter TargetName="Up" Property="Visibility" Value="Visible"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key="RbGrip" TargetType="Thumb">
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="Thumb">
            <Border Background="Transparent"/>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key="RbScrollThumb" TargetType="Thumb">
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="Thumb">
            <Border x:Name="Bd" Background="{DynamicResource ThumbBrush}" CornerRadius="4" Margin="2"/>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True">
                <Setter TargetName="Bd" Property="Background" Value="{DynamicResource SubText}"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style x:Key="RbPage" TargetType="RepeatButton">
      <Setter Property="Focusable" Value="False"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="RepeatButton">
            <Border Background="Transparent"/>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style TargetType="ScrollBar">
      <Setter Property="Width" Value="12"/>
      <Setter Property="MinWidth" Value="12"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="ScrollBar">
            <Border Background="{DynamicResource Field}">
              <Track x:Name="PART_Track" IsDirectionReversed="True">
                <Track.DecreaseRepeatButton>
                  <RepeatButton Command="ScrollBar.PageUpCommand" Style="{DynamicResource RbPage}"/>
                </Track.DecreaseRepeatButton>
                <Track.Thumb>
                  <Thumb Style="{DynamicResource RbScrollThumb}"/>
                </Track.Thumb>
                <Track.IncreaseRepeatButton>
                  <RepeatButton Command="ScrollBar.PageDownCommand" Style="{DynamicResource RbPage}"/>
                </Track.IncreaseRepeatButton>
              </Track>
            </Border>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
      <Style.Triggers>
        <Trigger Property="Orientation" Value="Horizontal">
          <Setter Property="Width" Value="Auto"/>
          <Setter Property="MinWidth" Value="0"/>
          <Setter Property="Height" Value="12"/>
          <Setter Property="MinHeight" Value="12"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="ScrollBar">
                <Border Background="{DynamicResource Field}">
                  <Track x:Name="PART_Track" IsDirectionReversed="False">
                    <Track.DecreaseRepeatButton>
                      <RepeatButton Command="ScrollBar.PageLeftCommand" Style="{DynamicResource RbPage}"/>
                    </Track.DecreaseRepeatButton>
                    <Track.Thumb>
                      <Thumb Style="{DynamicResource RbScrollThumb}"/>
                    </Track.Thumb>
                    <Track.IncreaseRepeatButton>
                      <RepeatButton Command="ScrollBar.PageRightCommand" Style="{DynamicResource RbPage}"/>
                    </Track.IncreaseRepeatButton>
                  </Track>
                </Border>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Trigger>
      </Style.Triggers>
    </Style>
    <Style TargetType="TextBlock">
      <Setter Property="Foreground" Value="{DynamicResource Text}"/>
    </Style>
    <Style TargetType="CheckBox">
      <Setter Property="Foreground" Value="{DynamicResource Text}"/>
      <Setter Property="VerticalAlignment" Value="Center"/>
      <Setter Property="Cursor" Value="Hand"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="CheckBox">
            <StackPanel Orientation="Horizontal" Background="Transparent">
              <Border x:Name="Box" Width="16" Height="16" CornerRadius="3" Background="{DynamicResource Field}"
                      BorderBrush="{DynamicResource Border}" BorderThickness="1" VerticalAlignment="Center">
                <Path x:Name="Tick" Data="M3,8 L6.5,11.5 L13,4" Stroke="{DynamicResource OnBlue}" StrokeThickness="2"
                      Visibility="Collapsed"/>
              </Border>
              <ContentPresenter Margin="6,0,0,0" VerticalAlignment="Center"/>
            </StackPanel>
            <ControlTemplate.Triggers>
              <Trigger Property="IsChecked" Value="True">
                <Setter TargetName="Box" Property="Background" Value="{DynamicResource Blue}"/>
                <Setter TargetName="Box" Property="BorderBrush" Value="{DynamicResource Blue}"/>
                <Setter TargetName="Tick" Property="Visibility" Value="Visible"/>
              </Trigger>
              <Trigger Property="IsMouseOver" Value="True">
                <Setter TargetName="Box" Property="BorderBrush" Value="{DynamicResource Blue}"/>
              </Trigger>
              <Trigger Property="IsEnabled" Value="False">
                <Setter TargetName="Box" Property="Opacity" Value="0.5"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style TargetType="TextBox">
      <Setter Property="Background" Value="{DynamicResource Field}"/>
      <Setter Property="Foreground" Value="{DynamicResource Text}"/>
      <Setter Property="BorderBrush" Value="{DynamicResource Border}"/>
      <Setter Property="CaretBrush" Value="{DynamicResource Text}"/>
      <Setter Property="SelectionBrush" Value="{DynamicResource Blue}"/>
      <Setter Property="Width" Value="56"/>
      <Setter Property="Height" Value="26"/>
      <Setter Property="Margin" Value="4,0,10,0"/>
      <Setter Property="VerticalContentAlignment" Value="Center"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="TextBox">
            <Border x:Name="Bd" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                    BorderThickness="1" CornerRadius="3">
              <Grid>
                <TextBlock x:Name="Hint" Text="{TemplateBinding Tag}" Foreground="{DynamicResource SubText}"
                           Margin="6,0" VerticalAlignment="Center" Visibility="Collapsed" IsHitTestVisible="False"/>
                <ScrollViewer x:Name="PART_ContentHost" Margin="3,0" VerticalAlignment="Center"/>
              </Grid>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="Text" Value="">
                <Setter TargetName="Hint" Property="Visibility" Value="Visible"/>
              </Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True">
                <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource Blue}"/>
              </Trigger>
              <Trigger Property="IsEnabled" Value="False">
                <Setter TargetName="Bd" Property="Opacity" Value="0.5"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style TargetType="ToolTip">
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="ToolTip">
            <Border Background="{DynamicResource Bar}" BorderBrush="{DynamicResource Border}" BorderThickness="1"
                    CornerRadius="4" Padding="8,5">
              <ContentPresenter TextElement.Foreground="{DynamicResource Text}"/>
            </Border>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style TargetType="DataGrid">
      <Setter Property="Background" Value="{DynamicResource Field}"/>
      <Setter Property="Foreground" Value="{DynamicResource Text}"/>
      <Setter Property="BorderBrush" Value="{DynamicResource Border}"/>
      <Setter Property="RowBackground" Value="{DynamicResource Field}"/>
      <Setter Property="AlternatingRowBackground" Value="{DynamicResource Alt}"/>
      <Setter Property="HorizontalGridLinesBrush" Value="{DynamicResource Line}"/>
      <Setter Property="VerticalGridLinesBrush" Value="{DynamicResource Line}"/>
      <Setter Property="HeadersVisibility" Value="Column"/>
      <Setter Property="AutoGenerateColumns" Value="False"/>
      <Setter Property="IsReadOnly" Value="True"/>
      <Setter Property="CanUserAddRows" Value="False"/>
      <Setter Property="SelectionMode" Value="Extended"/>
      <Setter Property="RowHeight" Value="24"/>
    </Style>
    <Style TargetType="DataGridColumnHeader">
      <Setter Property="Foreground" Value="{DynamicResource SubText}"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="DataGridColumnHeader">
            <Border Background="{DynamicResource Head}" BorderBrush="{DynamicResource Line}"
                    BorderThickness="0,0,1,1" Padding="8,6">
              <Grid>
                <ContentPresenter VerticalAlignment="Center"/>
                <Path x:Name="Arrow" Data="M0,0 L4,4 L8,0" Stroke="{DynamicResource SubText}" StrokeThickness="1.4"
                      HorizontalAlignment="Right" VerticalAlignment="Center" Visibility="Collapsed"/>
              </Grid>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property="SortDirection" Value="Ascending">
                <Setter TargetName="Arrow" Property="Visibility" Value="Visible"/>
                <Setter TargetName="Arrow" Property="Data" Value="M0,4 L4,0 L8,4"/>
              </Trigger>
              <Trigger Property="SortDirection" Value="Descending">
                <Setter TargetName="Arrow" Property="Visibility" Value="Visible"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
    <Style TargetType="DataGridRow">
      <Style.Triggers>
        <Trigger Property="IsMouseOver" Value="True">
          <Setter Property="Background" Value="{DynamicResource Hover}"/>
        </Trigger>
        <Trigger Property="IsSelected" Value="True">
          <Setter Property="Background" Value="{DynamicResource Select}"/>
        </Trigger>
      </Style.Triggers>
    </Style>
    <Style TargetType="DataGridCell">
      <Setter Property="Foreground" Value="{DynamicResource Text}"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="DataGridCell">
            <Border Background="{TemplateBinding Background}" Padding="6,0">
              <ContentPresenter VerticalAlignment="Center"/>
            </Border>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
      <Style.Triggers>
        <Trigger Property="IsSelected" Value="True">
          <Setter Property="Background" Value="{DynamicResource Select}"/>
          <Setter Property="Foreground" Value="{DynamicResource Text}"/>
        </Trigger>
      </Style.Triggers>
    </Style>
  </Window.Resources>
  <Grid x:Name="RootGrid">
    <Border x:Name="RootBorder" Background="{DynamicResource Body}" BorderBrush="{DynamicResource Edge}"
            BorderThickness="1" CornerRadius="6">
      <DockPanel x:Name="RootDock" LastChildFill="True">
        <Border x:Name="Header" DockPanel.Dock="Top" Background="{DynamicResource Bar}" Height="46"
                Padding="10,0,6,0" CornerRadius="6,6,0,0">
          <DockPanel LastChildFill="False">
            <Image x:Name="HeaderIcon" Width="24" Height="24" Margin="0,0,10,0" DockPanel.Dock="Left"/>
            <TextBlock Text="RevoBIM" Foreground="{DynamicResource Blue}" FontWeight="Bold" FontSize="20"
                       VerticalAlignment="Center" DockPanel.Dock="Left"/>
            <TextBlock x:Name="ToolTitle" Text="__TITLE__" Foreground="{DynamicResource Orange}" FontWeight="SemiBold"
                       FontSize="15" Margin="10,3,0,0" VerticalAlignment="Center" DockPanel.Dock="Left"/>
            <Button x:Name="CloseBtn" Style="{DynamicResource RbClose}" DockPanel.Dock="Right" ToolTip="Close"/>
            <Button x:Name="FullBtn" Style="{DynamicResource RbIcon}" DockPanel.Dock="Right" ToolTip="Full screen (F11)">
              <Border Width="13" Height="11" BorderBrush="{DynamicResource Text}" BorderThickness="1.4"/>
            </Button>
            <Button x:Name="ShrinkBtn" Style="{DynamicResource RbShrinkButton}" DockPanel.Dock="Right"
                    ToolTip="Shrink to taskbar (Ctrl+Shift+H)"/>
            <TextBlock x:Name="VersionText" Text="v__VERSION__" Foreground="{DynamicResource SubText}" FontSize="11"
                       VerticalAlignment="Center" Margin="10,0,8,0" DockPanel.Dock="Right"/>
            <Button x:Name="ThemeChip" Style="{DynamicResource RbButton}" Padding="10,3" Background="{DynamicResource Head}"
                    DockPanel.Dock="Right" ToolTip="Theme: Auto follows Revit's canvas">
              <TextBlock x:Name="ThemeText" Text="Auto"/>
            </Button>
          </DockPanel>
        </Border>
        <Border x:Name="Footer" DockPanel.Dock="Bottom" Background="{DynamicResource Bar}" Padding="12,8"
                CornerRadius="0,0,6,6">
          <DockPanel LastChildFill="True">
            <CheckBox x:Name="DebugTick" Content="Debug" DockPanel.Dock="Left" Margin="0,0,14,0"/>
            <StackPanel Orientation="Horizontal" DockPanel.Dock="Right">__FOOTER__</StackPanel>
            <TextBlock x:Name="StatusText" Text="" Foreground="{DynamicResource SubText}" VerticalAlignment="Center"
                       TextTrimming="CharacterEllipsis"/>
          </DockPanel>
        </Border>
        <Grid x:Name="Body" Margin="12">__BODY__</Grid>
      </DockPanel>
    </Border>
    <Grid x:Name="Grips">
      <Thumb x:Name="GripL" Style="{DynamicResource RbGrip}" Width="5" HorizontalAlignment="Left" Margin="0,8" Cursor="SizeWE"/>
      <Thumb x:Name="GripR" Style="{DynamicResource RbGrip}" Width="5" HorizontalAlignment="Right" Margin="0,8" Cursor="SizeWE"/>
      <Thumb x:Name="GripT" Style="{DynamicResource RbGrip}" Height="5" VerticalAlignment="Top" Margin="8,0" Cursor="SizeNS"/>
      <Thumb x:Name="GripB" Style="{DynamicResource RbGrip}" Height="5" VerticalAlignment="Bottom" Margin="8,0" Cursor="SizeNS"/>
      <Thumb x:Name="GripTL" Style="{DynamicResource RbGrip}" Width="8" Height="8" HorizontalAlignment="Left" VerticalAlignment="Top" Cursor="SizeNWSE"/>
      <Thumb x:Name="GripTR" Style="{DynamicResource RbGrip}" Width="8" Height="8" HorizontalAlignment="Right" VerticalAlignment="Top" Cursor="SizeNESW"/>
      <Thumb x:Name="GripBL" Style="{DynamicResource RbGrip}" Width="8" Height="8" HorizontalAlignment="Left" VerticalAlignment="Bottom" Cursor="SizeNESW"/>
      <Thumb x:Name="GripBR" Style="{DynamicResource RbGrip}" Width="8" Height="8" HorizontalAlignment="Right" VerticalAlignment="Bottom" Cursor="SizeNWSE"/>
    </Grid>
  </Grid>
</Window>
""";

        public const string ScansBody = """
  <Grid.ColumnDefinitions>
    <ColumnDefinition Width="*"/>
    <ColumnDefinition Width="230"/>
  </Grid.ColumnDefinitions>
  <DataGrid x:Name="Grid" Grid.Column="0">
    <DataGrid.Columns>
      <DataGridTextColumn Header="Cloud" Binding="{Binding Cloud}" Width="2*" MinWidth="120"/>
      <DataGridTextColumn Header="Scan" Binding="{Binding Scan}" Width="2*" MinWidth="110"/>
      <DataGridTextColumn Header="X m" Binding="{Binding X}" Width="*" MinWidth="60"/>
      <DataGridTextColumn Header="Y m" Binding="{Binding Y}" Width="*" MinWidth="60"/>
      <DataGridTextColumn Header="Z m" Binding="{Binding Z}" Width="*" MinWidth="50"/>
      <DataGridTextColumn Header="Shown here" Binding="{Binding Shown}" Width="*" MinWidth="80"/>
    </DataGrid.Columns>
  </DataGrid>
  <StackPanel Grid.Column="1" Margin="12,0,0,0">
    <TextBlock Text="View" Foreground="{DynamicResource SubText}"/>
    <TextBlock x:Name="ViewName" Text="" FontWeight="SemiBold" Margin="0,2,0,12" TextWrapping="Wrap"/>
    <TextBlock Text="Go to scan, facing" Foreground="{DynamicResource SubText}" Margin="0,0,0,4"/>
    <StackPanel Orientation="Horizontal" Margin="0,0,0,12">
      <RadioButton x:Name="FaceN" Content="N" GroupName="Face" Style="{DynamicResource RbToggle}"/>
      <RadioButton x:Name="FaceE" Content="E" GroupName="Face" Style="{DynamicResource RbToggle}"/>
      <RadioButton x:Name="FaceS" Content="S" GroupName="Face" Style="{DynamicResource RbToggle}"/>
      <RadioButton x:Name="FaceW" Content="W" GroupName="Face" Style="{DynamicResource RbToggle}"/>
    </StackPanel>
    <TextBlock Text="Selected scans in this view" Foreground="{DynamicResource SubText}" Margin="0,0,0,4"/>
    <UniformGrid Columns="2" Margin="0,0,0,12">
      <Button x:Name="IsolateBtn" Style="{DynamicResource RbButton}" Content="Isolate" Margin="0,0,4,4"/>
      <Button x:Name="HideBtn" Style="{DynamicResource RbButton}" Content="Hide" Margin="0,0,0,4"/>
      <Button x:Name="ShowAllBtn" Style="{DynamicResource RbButton}" Content="Show all" Margin="0,0,4,0"/>
      <Button x:Name="RefreshBtn" Style="{DynamicResource RbButton}" Content="Refresh" Margin="0"/>
    </UniformGrid>
    <TextBlock Text="Colours" Foreground="{DynamicResource SubText}" Margin="0,0,0,4"/>
    <UniformGrid Columns="2">
      <Button x:Name="ColourBtn" Style="{DynamicResource RbButton}" Content="Colour by scan" Margin="0,0,4,0"/>
      <Button x:Name="ClearBtn" Style="{DynamicResource RbButton}" Content="Clear colours" Margin="0"/>
    </UniformGrid>
    <TextBlock Text="Each scan gets its own colour, so overlaps and gaps between scan positions show up."
               Foreground="{DynamicResource SubText}" TextWrapping="Wrap" Margin="0,8,0,0"/>
  </StackPanel>
""";

        public const string SettingsBody = """
  <Grid.ColumnDefinitions>
    <ColumnDefinition Width="3*" MinWidth="280"/>
    <ColumnDefinition Width="2*" MinWidth="280"/>
  </Grid.ColumnDefinitions>
  <DockPanel Grid.Column="0" Margin="0,0,14,0">
    <StackPanel DockPanel.Dock="Top" Orientation="Horizontal" Margin="0,0,0,6">
      <Border Width="4" Height="16" Background="{DynamicResource Blue}" CornerRadius="2" Margin="0,0,8,0"/>
      <TextBlock Text="Cloud Slice - section view type" FontWeight="SemiBold"/>
    </StackPanel>
    <TextBox x:Name="TypeSearch" DockPanel.Dock="Top" Width="Auto" Margin="0,0,0,6" Tag="Search section view types"/>
    <TextBlock x:Name="TypeNote" DockPanel.Dock="Bottom" Foreground="{DynamicResource SubText}" TextWrapping="Wrap"
               Margin="0,6,0,0"/>
    <DataGrid x:Name="TypeGrid" SelectionMode="Single">
      <DataGrid.Columns>
        <DataGridTextColumn Header="Section view type" Binding="{Binding Name}" Width="*"/>
      </DataGrid.Columns>
    </DataGrid>
  </DockPanel>
  <StackPanel Grid.Column="1">
    <StackPanel Orientation="Horizontal" Margin="0,0,0,8">
      <Border Width="4" Height="16" Background="{DynamicResource Blue}" CornerRadius="2" Margin="0,0,8,0"/>
      <TextBlock Text="Cloud Slice" FontWeight="SemiBold"/>
    </StackPanel>
    <Grid Margin="0,0,0,8">
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width="*"/>
        <ColumnDefinition Width="Auto"/>
      </Grid.ColumnDefinitions>
      <Grid.RowDefinitions>
        <RowDefinition Height="32"/><RowDefinition Height="32"/><RowDefinition Height="32"/><RowDefinition Height="32"/>
      </Grid.RowDefinitions>
      <TextBlock Grid.Row="0" Text="Slice depth (mm)" VerticalAlignment="Center"/>
      <TextBox x:Name="ThickBox" Grid.Row="0" Grid.Column="1" Width="70" Margin="0"/>
      <TextBlock Grid.Row="1" Text="Below the level (mm)" VerticalAlignment="Center"/>
      <TextBox x:Name="BelowBox" Grid.Row="1" Grid.Column="1" Width="70" Margin="0"/>
      <TextBlock Grid.Row="2" Text="Above the level over it (mm)" VerticalAlignment="Center"/>
      <TextBox x:Name="AboveBox" Grid.Row="2" Grid.Column="1" Width="70" Margin="0"/>
      <TextBlock Grid.Row="3" Text="No level above: height (mm)" VerticalAlignment="Center"/>
      <TextBox x:Name="NoAboveBox" Grid.Row="3" Grid.Column="1" Width="70" Margin="0"/>
    </Grid>
    <CheckBox x:Name="OrthoTick" Content="Square the slice to the plan" Margin="0,0,0,8"/>
    <CheckBox x:Name="KeepTplTick" Content="Keep the view type's own view template" Margin="0,0,0,16"/>
    <StackPanel Orientation="Horizontal" Margin="0,0,0,8">
      <Border Width="4" Height="16" Background="{DynamicResource Orange}" CornerRadius="2" Margin="0,0,8,0"/>
      <TextBlock Text="Scan Navigator camera" FontWeight="SemiBold"/>
    </StackPanel>
    <Grid>
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width="*"/>
        <ColumnDefinition Width="Auto"/>
      </Grid.ColumnDefinitions>
      <Grid.RowDefinitions>
        <RowDefinition Height="32"/><RowDefinition Height="32"/><RowDefinition Height="32"/>
      </Grid.RowDefinitions>
      <TextBlock Grid.Row="0" Text="Wider by (x)" VerticalAlignment="Center"/>
      <TextBox x:Name="WideBox" Grid.Row="0" Grid.Column="1" Width="70" Margin="0"/>
      <TextBlock Grid.Row="1" Text="Taller by (x)" VerticalAlignment="Center"/>
      <TextBox x:Name="TallBox" Grid.Row="1" Grid.Column="1" Width="70" Margin="0"/>
      <TextBlock Grid.Row="2" Text="Box round the scan (mm)" VerticalAlignment="Center"/>
      <TextBox x:Name="RadiusBox" Grid.Row="2" Grid.Column="1" Width="70" Margin="0"/>
    </Grid>
    <TextBlock Text="A new camera size applies to your scan view the next time you go to a scan."
               Foreground="{DynamicResource SubText}" TextWrapping="Wrap" Margin="0,8,0,0"/>
  </StackPanel>
""";

        public const string CleanerBody = """
  <Grid.ColumnDefinitions>
    <ColumnDefinition Width="3*" MinWidth="260"/>
    <ColumnDefinition Width="2*" MinWidth="220"/>
  </Grid.ColumnDefinitions>
  <DockPanel Grid.Column="0" Margin="0,0,14,0">
    <StackPanel DockPanel.Dock="Top" Orientation="Horizontal" Margin="0,0,0,6">
      <Border Width="4" Height="16" Background="{DynamicResource Blue}" CornerRadius="2" Margin="0,0,8,0"/>
      <TextBlock Text="Hidden so far" FontWeight="SemiBold"/>
    </StackPanel>
    <DataGrid x:Name="StepGrid">
      <DataGrid.Columns>
        <DataGridTextColumn Header="#" Binding="{Binding No}" Width="*" MinWidth="30"/>
        <DataGridTextColumn Header="Step" Binding="{Binding Kind}" Width="2*" MinWidth="80"/>
        <DataGridTextColumn Header="In view" Binding="{Binding View}" Width="4*" MinWidth="120"/>
      </DataGrid.Columns>
    </DataGrid>
  </DockPanel>
  <StackPanel Grid.Column="1">
    <StackPanel Orientation="Horizontal" Margin="0,0,0,8">
      <Border Width="4" Height="16" Background="{DynamicResource Blue}" CornerRadius="2" Margin="0,0,8,0"/>
      <TextBlock Text="Hide" FontWeight="SemiBold"/>
    </StackPanel>
    <Button x:Name="CutBtn" Style="{DynamicResource RbButton}" Content="Cut away" Margin="0,0,0,4"/>
    <TextBlock Text="Click the edge of what to keep, then a dot in what to hide. Repeats until Esc."
               Foreground="{DynamicResource SubText}" TextWrapping="Wrap" Margin="0,0,0,10"/>
    <Button x:Name="BoxBtn" Style="{DynamicResource RbButton}" Content="Keep box" Margin="0,0,0,4"/>
    <TextBlock Text="Drag a box: only the cloud inside it stays (at any depth)."
               Foreground="{DynamicResource SubText}" TextWrapping="Wrap" Margin="0,0,0,14"/>
    <StackPanel Orientation="Horizontal" Margin="0,0,0,8">
      <Border Width="4" Height="16" Background="{DynamicResource Orange}" CornerRadius="2" Margin="0,0,8,0"/>
      <TextBlock Text="Back" FontWeight="SemiBold"/>
    </StackPanel>
    <UniformGrid Columns="2">
      <Button x:Name="UndoBtn" Style="{DynamicResource RbButton}" Content="Undo last" Margin="0,0,4,0"/>
      <Button x:Name="ResetBtn" Style="{DynamicResource RbButton}" Content="Reset" Margin="0"/>
    </UniformGrid>
    <TextBlock Text="Temporary: not saved with the model, shown in every view, reset when this window closes."
               Foreground="{DynamicResource SubText}" TextWrapping="Wrap" Margin="0,10,0,0"/>
  </StackPanel>
""";

        public const string DeviationBody = """
  <Grid.RowDefinitions>
    <RowDefinition Height="Auto"/>
    <RowDefinition Height="*"/>
  </Grid.RowDefinitions>
  <WrapPanel Grid.Row="0" Margin="0,0,0,8">
    <Button x:Name="UseSelBtn" Style="{DynamicResource RbButton}" Content="Use selection" Margin="0,0,4,0"/>
    <Button x:Name="PickBtn" Style="{DynamicResource RbButton}" Content="Pick elements" Margin="0,0,16,0"/>
    <TextBlock Text="OK up to" VerticalAlignment="Center"/>
    <TextBox x:Name="OkBox"/>
    <TextBlock Text="Check up to" VerticalAlignment="Center"/>
    <TextBox x:Name="WarnBox"/>
    <TextBlock Text="Search margin" VerticalAlignment="Center"/>
    <TextBox x:Name="MarginBox"/>
    <TextBlock Text="mm" VerticalAlignment="Center" Foreground="{DynamicResource SubText}"/>
  </WrapPanel>
  <DataGrid x:Name="Grid" Grid.Row="1">
    <DataGrid.Columns>
      <DataGridTextColumn Header="ID" Binding="{Binding ID}" Width="80"/>
      <DataGridTextColumn Header="Category" Binding="{Binding Category}" Width="110"/>
      <DataGridTextColumn Header="Type" Binding="{Binding Type}" Width="*"/>
      <DataGridTextColumn Header="Size" Binding="{Binding Size}" Width="90"/>
      <DataGridTextColumn Header="Points" Binding="{Binding Points}" Width="60"/>
      <DataGridTextColumn Header="Horiz mm" Binding="{Binding Horiz}" Width="70"/>
      <DataGridTextColumn Header="Vert mm" Binding="{Binding Vert}" Width="70"/>
      <DataGridTextColumn Header="Size delta mm" Binding="{Binding SizeDelta}" Width="90"/>
      <DataGridTextColumn Header="95% dev mm" Binding="{Binding P95}" Width="80"/>
      <DataGridTextColumn Header="Status" Binding="{Binding Status}" Width="100">
        <DataGridTextColumn.ElementStyle>
          <Style TargetType="TextBlock">
            <Setter Property="FontWeight" Value="SemiBold"/>
            <Setter Property="Foreground" Value="{DynamicResource SubText}"/>
            <Style.Triggers>
              <DataTrigger Binding="{Binding StatusKey}" Value="OK">
                <Setter Property="Foreground" Value="{DynamicResource Green}"/>
              </DataTrigger>
              <DataTrigger Binding="{Binding StatusKey}" Value="Check">
                <Setter Property="Foreground" Value="{DynamicResource Orange}"/>
              </DataTrigger>
              <DataTrigger Binding="{Binding StatusKey}" Value="Off">
                <Setter Property="Foreground" Value="{DynamicResource Red}"/>
              </DataTrigger>
            </Style.Triggers>
          </Style>
        </DataGridTextColumn.ElementStyle>
      </DataGridTextColumn>
    </DataGrid.Columns>
  </DataGrid>
""";
    }
}
