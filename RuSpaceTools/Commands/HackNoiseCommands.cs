using System.Globalization;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game.ModAPI;

namespace RuSpaceTools
{
    // Admin commands of the capture markers (Features/HackNoise.cs).
    public class HackNoiseCommands : PluginCommandModule
    {
        [Command("hacknoise test", "Метка захвата рядом с вами, как при настоящем захвате, только администраторам: !hacknoise test [радиус, м]")]
        [Permission(MyPromoteLevel.Admin)]
        public void Test(string radius = null)
        {
            double r = Config.HackMarkerRadius;
            if (radius != null && (!double.TryParse(radius.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out r) || r < 0))
            {
                Respond("Радиус должен быть числом метров, например: !hacknoise test 1000");
                return;
            }
            Respond(HackNoise.Test(Context.Player, r));
        }

        [Command("hacknoise status", "Состояние меток захвата: сколько гридов отслеживается, сколько захватов и уведомлений с запуска")]
        [Permission(MyPromoteLevel.Admin)]
        public void Status()
        {
            Respond(HackNoise.Status());
        }
    }
}
