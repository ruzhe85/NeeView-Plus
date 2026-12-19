using NeeView.Properties;
using System.Windows.Data;


namespace NeeView
{
    public class ToggleUpscaleCommand : CommandElement
    {
        public ToggleUpscaleCommand()
        {
            this.Group = TextResources.GetString("CommandGroup.Effect");
            this.ShortCutKey = new ShortcutKey("Ctrl+Shift+R");
            this.IsShowMessage = true;

            this.ParameterSource = new CommandParameterSource(new ToggleCommandParameter());
        }

        public override BindingBase CreateIsCheckedBinding()
        {
            return new Binding(nameof(UpscaleConfig.IsEnabled)) { Mode = BindingMode.OneWay, Source = Config.Current.Upscale };
        }

        public override string ExecuteMessage(object? sender, CommandContext e)
        {
            var state = CommandElementTools.GetState(e, Config.Current.Upscale.IsEnabled);
            return GetStateExecuteMessage(state);
        }

        public override bool CanExecute(object? sender, CommandContext e)
        {
            return !NowLoading.Current.IsDisplayNowLoading;
        }

        [MethodArgument("ToggleCommand.Execute.Remarks")]
        public override void Execute(object? sender, CommandContext e)
        {
            var state = CommandElementTools.GetState(e, Config.Current.Upscale.IsEnabled);
            Config.Current.Upscale.IsEnabled = state;
        }
    }
}
