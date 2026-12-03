using System.Windows;
using System.Windows.Markup;

namespace TLOUSceneEditor.Unity;

/// <summary>The look of the Asset Viewer's controls (dark lists, drop downs, sliders, check boxes, scroll bars, tool tips).</summary>
public static class SdkViewerStyle
{
	private static ResourceDictionary? _d;

	public static ResourceDictionary Resources => _d ??= (ResourceDictionary)XamlReader.Parse(Xaml);

	public static Style Get(string key) => (Style)Resources[key];

	private const string Xaml = """
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <SolidColorBrush x:Key="Text" Color="#E4E4E4"/>
  <SolidColorBrush x:Key="Dim" Color="#A3A6AB"/>
  <SolidColorBrush x:Key="Side" Color="#262728"/>
  <SolidColorBrush x:Key="Field" Color="#18191A"/>
  <SolidColorBrush x:Key="Edge" Color="#3C3E41"/>
  <SolidColorBrush x:Key="Hover" Color="#34363A"/>
  <SolidColorBrush x:Key="Pick" Color="#2C5D87"/>
  <SolidColorBrush x:Key="Accent" Color="#4C9BE8"/>

  <Style x:Key="Thumb" TargetType="Thumb">
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Thumb"><Border x:Name="B" CornerRadius="4" Background="#55585C" Margin="2"/>
      <ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="Background" Value="#74787D"/></Trigger></ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key="NoBtn" TargetType="RepeatButton">
    <Setter Property="Focusable" Value="False"/><Setter Property="Opacity" Value="0"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType="ScrollBar">
    <Setter Property="Width" Value="12"/><Setter Property="MinWidth" Value="0"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ScrollBar">
      <Grid Background="Transparent"><Track x:Name="PART_Track" IsDirectionReversed="True">
        <Track.DecreaseRepeatButton><RepeatButton Command="ScrollBar.PageUpCommand" Style="{StaticResource NoBtn}"/></Track.DecreaseRepeatButton>
        <Track.IncreaseRepeatButton><RepeatButton Command="ScrollBar.PageDownCommand" Style="{StaticResource NoBtn}"/></Track.IncreaseRepeatButton>
        <Track.Thumb><Thumb Style="{StaticResource Thumb}"/></Track.Thumb></Track></Grid>
    </ControlTemplate></Setter.Value></Setter>
    <Style.Triggers><Trigger Property="Orientation" Value="Horizontal"><Setter Property="Width" Value="Auto"/><Setter Property="Height" Value="0"/></Trigger></Style.Triggers>
  </Style>

  <Style TargetType="ToolTip">
    <Setter Property="Foreground" Value="#DADADA"/><Setter Property="Background" Value="#101112"/><Setter Property="BorderBrush" Value="#3C3E41"/><Setter Property="Padding" Value="8,5"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ToolTip"><Border Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1" CornerRadius="4" Padding="{TemplateBinding Padding}" MaxWidth="460"><ContentPresenter/></Border></ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style x:Key="Search" TargetType="TextBox">
    <Setter Property="Foreground" Value="{StaticResource Text}"/><Setter Property="CaretBrush" Value="{StaticResource Text}"/><Setter Property="FontSize" Value="13"/>
    <Setter Property="Height" Value="32"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="TextBox">
      <Border x:Name="B" Background="{StaticResource Field}" BorderBrush="{StaticResource Edge}" BorderThickness="1" CornerRadius="5">
        <Grid>
          <TextBlock Text="&#xE721;" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="12" Foreground="{StaticResource Dim}" Margin="10,0,0,0" VerticalAlignment="Center"/>
          <TextBlock x:Name="Hint" Text="{TemplateBinding Tag}" Foreground="#7C8086" Margin="32,0,0,0" VerticalAlignment="Center" Visibility="Collapsed" IsHitTestVisible="False"/>
          <ScrollViewer x:Name="PART_ContentHost" Margin="30,0,6,0" VerticalAlignment="Center" Focusable="False"/>
        </Grid>
      </Border>
      <ControlTemplate.Triggers>
        <Trigger Property="Text" Value=""><Setter TargetName="Hint" Property="Visibility" Value="Visible"/></Trigger>
        <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="B" Property="BorderBrush" Value="{StaticResource Accent}"/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style TargetType="TextBox">
    <Setter Property="Foreground" Value="{StaticResource Text}"/><Setter Property="CaretBrush" Value="{StaticResource Text}"/><Setter Property="FontSize" Value="12.5"/>
    <Setter Property="Height" Value="26"/><Setter Property="TextAlignment" Value="Center"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="TextBox">
      <Border x:Name="B" Background="{StaticResource Field}" BorderBrush="{StaticResource Edge}" BorderThickness="1" CornerRadius="4"><ScrollViewer x:Name="PART_ContentHost" Margin="3,0" VerticalAlignment="Center" Focusable="False"/></Border>
      <ControlTemplate.Triggers><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="B" Property="BorderBrush" Value="{StaticResource Accent}"/></Trigger></ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType="ListBox">
    <Setter Property="Background" Value="Transparent"/><Setter Property="BorderThickness" Value="0"/><Setter Property="Foreground" Value="{StaticResource Text}"/><Setter Property="FontSize" Value="13"/>
    <Setter Property="ScrollViewer.HorizontalScrollBarVisibility" Value="Disabled"/>
    <Setter Property="HorizontalContentAlignment" Value="Stretch"/>
    <Setter Property="VirtualizingPanel.ScrollUnit" Value="Pixel"/>
  </Style>
  <Style TargetType="ListBoxItem">
    <Setter Property="Foreground" Value="{StaticResource Text}"/><Setter Property="FocusVisualStyle" Value="{x:Null}"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ListBoxItem">
      <Border x:Name="B" Background="Transparent" CornerRadius="4" Padding="10,6" Margin="0,1"><ContentPresenter/></Border>
      <ControlTemplate.Triggers>
        <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="Background" Value="{StaticResource Hover}"/></Trigger>
        <Trigger Property="IsSelected" Value="True"><Setter TargetName="B" Property="Background" Value="{StaticResource Pick}"/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <DataTemplate x:Key="Row">
    <DockPanel ToolTip="{Binding Tip}" LastChildFill="True">
      <TextBlock DockPanel.Dock="Right" Text="{Binding Side}" Foreground="#A3A6AB" FontSize="12" Margin="8,0,0,0" VerticalAlignment="Center"/>
      <StackPanel>
        <TextBlock Text="{Binding Title}" TextTrimming="CharacterEllipsis"/>
        <TextBlock x:Name="S" Text="{Binding Sub}" Foreground="#A3A6AB" FontSize="11.5" TextTrimming="CharacterEllipsis"/>
      </StackPanel>
    </DockPanel>
    <DataTemplate.Triggers><DataTrigger Binding="{Binding Sub}" Value=""><Setter TargetName="S" Property="Visibility" Value="Collapsed"/></DataTrigger></DataTemplate.Triggers>
  </DataTemplate>

  <Style TargetType="ComboBoxItem">
    <Setter Property="Foreground" Value="{StaticResource Text}"/><Setter Property="FocusVisualStyle" Value="{x:Null}"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBoxItem">
      <Border x:Name="B" Background="Transparent" CornerRadius="3" Padding="9,5" Margin="3,1"><ContentPresenter/></Border>
      <ControlTemplate.Triggers>
        <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="B" Property="Background" Value="{StaticResource Hover}"/></Trigger>
        <Trigger Property="IsSelected" Value="True"><Setter TargetName="B" Property="Background" Value="{StaticResource Pick}"/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType="ComboBox">
    <Setter Property="Foreground" Value="{StaticResource Text}"/><Setter Property="FontSize" Value="12.5"/><Setter Property="Height" Value="28"/><Setter Property="FocusVisualStyle" Value="{x:Null}"/><Setter Property="MaxDropDownHeight" Value="420"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBox">
      <Grid>
        <ToggleButton x:Name="T" Focusable="False" ClickMode="Press" IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}">
          <ToggleButton.Template><ControlTemplate TargetType="ToggleButton">
            <Border x:Name="B" Background="#18191A" BorderBrush="#3C3E41" BorderThickness="1" CornerRadius="4"><TextBlock Text="&#xE70D;" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="9" Foreground="#A3A6AB" HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,9,0"/></Border>
            <ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="BorderBrush" Value="#6A6E73"/></Trigger></ControlTemplate.Triggers>
          </ControlTemplate></ToggleButton.Template>
        </ToggleButton>
        <ContentPresenter Content="{TemplateBinding SelectionBoxItem}" ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}" Margin="10,0,26,0" VerticalAlignment="Center" HorizontalAlignment="Left" IsHitTestVisible="False"/>
        <Popup x:Name="PART_Popup" IsOpen="{TemplateBinding IsDropDownOpen}" Placement="Bottom" AllowsTransparency="True" Focusable="False" PopupAnimation="Fade">
          <Border Background="#202122" BorderBrush="#4A4D51" BorderThickness="1" CornerRadius="5" Margin="0,3,0,8" MinWidth="{TemplateBinding ActualWidth}" MaxHeight="{TemplateBinding MaxDropDownHeight}">
            <ScrollViewer VerticalScrollBarVisibility="Auto" Margin="0,3"><ItemsPresenter/></ScrollViewer>
          </Border>
        </Popup>
      </Grid>
      <ControlTemplate.Triggers>
        <Trigger Property="IsKeyboardFocusWithin" Value="True"><Setter Property="Panel.ZIndex" Value="1"/></Trigger>
        <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.4"/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style TargetType="CheckBox">
    <Setter Property="Foreground" Value="{StaticResource Text}"/><Setter Property="FocusVisualStyle" Value="{x:Null}"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="CheckBox">
      <DockPanel Background="Transparent">
        <Border x:Name="B" DockPanel.Dock="Left" Width="16" Height="16" CornerRadius="3" Background="#18191A" BorderBrush="#5A5D61" BorderThickness="1" VerticalAlignment="Center"><TextBlock x:Name="C" Text="&#xE73E;" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="10" Foreground="White" HorizontalAlignment="Center" VerticalAlignment="Center" Visibility="Collapsed"/></Border>
        <ContentPresenter Margin="8,0,0,0" VerticalAlignment="Center"/>
      </DockPanel>
      <ControlTemplate.Triggers>
        <Trigger Property="IsChecked" Value="True"><Setter TargetName="C" Property="Visibility" Value="Visible"/><Setter TargetName="B" Property="Background" Value="{StaticResource Accent}"/><Setter TargetName="B" Property="BorderBrush" Value="{StaticResource Accent}"/></Trigger>
        <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="BorderBrush" Value="#9CA1A7"/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style TargetType="Slider">
    <Setter Property="FocusVisualStyle" Value="{x:Null}"/><Setter Property="Focusable" Value="False"/><Setter Property="IsMoveToPointEnabled" Value="True"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Slider">
      <Grid Height="22" Background="Transparent">
        <Border Height="4" CornerRadius="2" Background="#55585C" VerticalAlignment="Center"/>
        <Track x:Name="PART_Track">
          <Track.DecreaseRepeatButton><RepeatButton Command="Slider.DecreaseLarge" Focusable="False"><RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Grid Background="Transparent"><Border Height="4" CornerRadius="2" Background="#4C9BE8" VerticalAlignment="Center"/></Grid></ControlTemplate></RepeatButton.Template></RepeatButton></Track.DecreaseRepeatButton>
          <Track.IncreaseRepeatButton><RepeatButton Command="Slider.IncreaseLarge" Style="{StaticResource NoBtn}"/></Track.IncreaseRepeatButton>
          <Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType="Thumb"><Ellipse Width="12" Height="12" Fill="White"/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
        </Track>
      </Grid>
    </ControlTemplate></Setter.Value></Setter>
  </Style>

  <Style x:Key="Btn" TargetType="Button">
    <Setter Property="Foreground" Value="{StaticResource Text}"/><Setter Property="Background" Value="#3A3C40"/><Setter Property="FontSize" Value="12.5"/><Setter Property="Height" Value="30"/><Setter Property="Padding" Value="12,0"/><Setter Property="FocusVisualStyle" Value="{x:Null}"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
      <Border x:Name="B" Background="{TemplateBinding Background}" CornerRadius="5" Padding="{TemplateBinding Padding}"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border>
      <ControlTemplate.Triggers>
        <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="Background" Value="#4B4E53"/></Trigger>
        <Trigger Property="IsPressed" Value="True"><Setter TargetName="B" Property="Background" Value="#2F3134"/></Trigger>
        <Trigger Property="IsEnabled" Value="False"><Setter TargetName="B" Property="Opacity" Value="0.4"/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key="Main" TargetType="Button" BasedOn="{StaticResource Btn}"><Setter Property="Background" Value="#2C6FB0"/><Setter Property="Foreground" Value="White"/></Style>
  <Style x:Key="Card" TargetType="Button" BasedOn="{StaticResource Btn}"><Setter Property="Height" Value="Auto"/><Setter Property="Padding" Value="8"/><Setter Property="Background" Value="#2E2F31"/></Style>
  <Style x:Key="Icon" TargetType="Button" BasedOn="{StaticResource Btn}">
    <Setter Property="FontFamily" Value="Segoe Fluent Icons, Segoe MDL2 Assets"/><Setter Property="FontSize" Value="13"/><Setter Property="Width" Value="30"/><Setter Property="Padding" Value="0"/><Setter Property="Background" Value="Transparent"/>
  </Style>

  <Style x:Key="Tab" TargetType="RadioButton">
    <Setter Property="Foreground" Value="{StaticResource Dim}"/><Setter Property="FontSize" Value="14"/><Setter Property="FocusVisualStyle" Value="{x:Null}"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="RadioButton">
      <Grid Background="Transparent" Margin="0,0,4,0"><ContentPresenter Margin="16,0" VerticalAlignment="Center"/><Border x:Name="L" Height="2" VerticalAlignment="Bottom" Background="Transparent" Margin="12,0"/></Grid>
      <ControlTemplate.Triggers>
        <Trigger Property="IsMouseOver" Value="True"><Setter Property="Foreground" Value="White"/></Trigger>
        <Trigger Property="IsChecked" Value="True"><Setter Property="Foreground" Value="White"/><Setter TargetName="L" Property="Background" Value="{StaticResource Accent}"/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key="Seg" TargetType="RadioButton">
    <Setter Property="Foreground" Value="{StaticResource Dim}"/><Setter Property="FontSize" Value="12.5"/><Setter Property="FocusVisualStyle" Value="{x:Null}"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="RadioButton">
      <Border x:Name="B" Background="Transparent" CornerRadius="4" Margin="2" Padding="10,0"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border>
      <ControlTemplate.Triggers>
        <Trigger Property="IsMouseOver" Value="True"><Setter Property="Foreground" Value="White"/></Trigger>
        <Trigger Property="IsChecked" Value="True"><Setter Property="Foreground" Value="White"/><Setter TargetName="B" Property="Background" Value="{StaticResource Pick}"/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style x:Key="Toggle" TargetType="ToggleButton">
    <Setter Property="Foreground" Value="{StaticResource Text}"/><Setter Property="FontSize" Value="12.5"/><Setter Property="Height" Value="30"/><Setter Property="FocusVisualStyle" Value="{x:Null}"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ToggleButton">
      <Border x:Name="B" Background="#B3202122" CornerRadius="5" Padding="12,0"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border>
      <ControlTemplate.Triggers>
        <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="Background" Value="#4B4E53"/></Trigger>
        <Trigger Property="IsChecked" Value="True"><Setter TargetName="B" Property="Background" Value="{StaticResource Pick}"/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
</ResourceDictionary>
""";
}
