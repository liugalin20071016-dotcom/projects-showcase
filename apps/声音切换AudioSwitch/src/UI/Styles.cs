using System.Windows;
using System.Windows.Markup;

namespace AudioSwitch.UI;

/// <summary>控件模板。颜色全部用 DynamicResource，由 Theme.Apply 写进窗口资源。</summary>
static class Styles
{
    public const string TextFont = "Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI";
    public const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";

    /// <summary>每个窗口一份（样式里的 DynamicResource 各自跟随窗口自己的主题资源）。</summary>
    public static ResourceDictionary Create() => (ResourceDictionary)XamlReader.Parse(Xaml);

    const string Xaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>

  <!-- 键盘焦点环：只在用键盘操作时出现 -->
  <Style x:Key='Focus'>
    <Setter Property='Control.Template'>
      <Setter.Value>
        <ControlTemplate>
          <Border CornerRadius='6' BorderThickness='2' BorderBrush='{DynamicResource FocusRing}' Margin='-1'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- 设备行 / 图标按钮 / 文字按钮共用：背景之上叠一层半透明悬停色，选中行的强调底色不会被盖掉 -->
  <Style x:Key='Plain' TargetType='Button'>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Foreground' Value='{DynamicResource Label}'/>
    <Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/>
    <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
    <Setter Property='Padding' Value='0'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Grid>
            <Border Background='{TemplateBinding Background}' CornerRadius='6'/>
            <Border x:Name='hv' Background='Transparent' CornerRadius='6'/>
            <ContentPresenter Margin='{TemplateBinding Padding}' VerticalAlignment='Center'
                              HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='hv' Property='Background' Value='{DynamicResource Hover}'/>
            </Trigger>
            <Trigger Property='IsPressed' Value='True'>
              <Setter TargetName='hv' Property='Background' Value='{DynamicResource Pressed}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='TrackFill' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='IsTabStop' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RepeatButton'>
          <Grid Background='Transparent'>
            <Border Height='4' CornerRadius='2' Background='{DynamicResource Accent}' VerticalAlignment='Center'/>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='TrackEmpty' TargetType='RepeatButton'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='IsTabStop' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RepeatButton'>
          <Grid Background='Transparent'>
            <Border Height='4' CornerRadius='2' Background='{DynamicResource Track}' VerticalAlignment='Center'/>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- Win11 风格滑块：外圈白色、内圈强调色，悬停变大、按住变小 -->
  <Style x:Key='Knob' TargetType='Thumb'>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Thumb'>
          <Grid Width='20' Height='20' Background='Transparent'>
            <Ellipse Fill='{DynamicResource ThumbFill}' Stroke='{DynamicResource ThumbStroke}' StrokeThickness='1'/>
            <Ellipse x:Name='dot' Width='12' Height='12' Fill='{DynamicResource Accent}' RenderTransformOrigin='0.5,0.5'>
              <Ellipse.RenderTransform><ScaleTransform x:Name='sc' ScaleX='0.86' ScaleY='0.86'/></Ellipse.RenderTransform>
            </Ellipse>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Trigger.EnterActions><BeginStoryboard><Storyboard>
                <DoubleAnimation Storyboard.TargetName='sc' Storyboard.TargetProperty='ScaleX' To='1.1' Duration='0:0:0.12'/>
                <DoubleAnimation Storyboard.TargetName='sc' Storyboard.TargetProperty='ScaleY' To='1.1' Duration='0:0:0.12'/>
              </Storyboard></BeginStoryboard></Trigger.EnterActions>
              <Trigger.ExitActions><BeginStoryboard><Storyboard>
                <DoubleAnimation Storyboard.TargetName='sc' Storyboard.TargetProperty='ScaleX' To='0.86' Duration='0:0:0.12'/>
                <DoubleAnimation Storyboard.TargetName='sc' Storyboard.TargetProperty='ScaleY' To='0.86' Duration='0:0:0.12'/>
              </Storyboard></BeginStoryboard></Trigger.ExitActions>
            </Trigger>
            <Trigger Property='IsDragging' Value='True'>
              <Setter TargetName='dot' Property='Width' Value='10'/>
              <Setter TargetName='dot' Property='Height' Value='10'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='Volume' TargetType='Slider'>
    <Setter Property='Minimum' Value='0'/>
    <Setter Property='Maximum' Value='100'/>
    <Setter Property='SmallChange' Value='2'/>
    <Setter Property='LargeChange' Value='10'/>
    <Setter Property='IsMoveToPointEnabled' Value='True'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Slider'>
          <Grid Height='32' Background='Transparent'>
            <Track x:Name='PART_Track'>
              <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource TrackFill}' Command='Slider.DecreaseLarge'/></Track.DecreaseRepeatButton>
              <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource TrackEmpty}' Command='Slider.IncreaseLarge'/></Track.IncreaseRepeatButton>
              <Track.Thumb><Thumb Style='{StaticResource Knob}'/></Track.Thumb>
            </Track>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";
}
