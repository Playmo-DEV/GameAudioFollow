using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace GameAudioFollow.Core
{
    // Commandes en ligne de commande, pensées pour le Stream Deck (action "Système > Ouvrir") :
    //   GameAudioFollow.exe --toggle Music              alterne la source entre ses deux sorties de bascule
    //   GameAudioFollow.exe --set Music "*G560*"        met la source en Manuel sur cette sortie (motif)
    //   GameAudioFollow.exe --set Music auto            remet la source en Automatique
    //   GameAudioFollow.exe --toggle-music              raccourci de --toggle Music
    // Commandes GoXLR (transmises à GoXLR Utility) :
    //   --goxlr-route Music LineOut [toggle|on|off]     route du routeur GoXLR (entrée -> sortie)
    //   --goxlr-profile "Mon profil"                    charge un profil GoXLR
    //   --goxlr-mute A|Music [toggle|on|off]            sourdine d'un potard (lettre ou canal)
    //   --goxlr-volume Music 60                         volume d'un canal, en %
    // Si l'application tourne déjà, la commande lui est transmise par un canal local (named pipe) puis ce
    // second processus se ferme ; sinon l'application démarre réduite et applique la commande.
    internal static class Commands
    {
        public const string Toggle = "toggle";
        public const string Set = "set";
        public const string GoXlrRoute = "goxlr-route";
        public const string GoXlrProfile = "goxlr-profile";
        public const string GoXlrMute = "goxlr-mute";
        public const string GoXlrVolume = "goxlr-volume";

        public static bool IsGoXlr(string[] command)
        {
            return command != null && command.Length > 0 && command[0].StartsWith("goxlr-", StringComparison.Ordinal);
        }

        public static string[] Extract(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i].ToLowerInvariant();
                if (arg == "--toggle-music")
                    return new[] { Toggle, "Music" };
                if (arg == "--toggle" && i + 1 < args.Length)
                    return new[] { Toggle, args[i + 1] };
                if (arg == "--set" && i + 2 < args.Length)
                    return new[] { Set, args[i + 1], args[i + 2] };
                if (arg == "--" + GoXlrRoute && i + 2 < args.Length)
                    return new[] { GoXlrRoute, args[i + 1], args[i + 2], i + 3 < args.Length ? args[i + 3] : "toggle" };
                if (arg == "--" + GoXlrProfile && i + 1 < args.Length)
                    return new[] { GoXlrProfile, args[i + 1] };
                if (arg == "--" + GoXlrMute && i + 1 < args.Length)
                    return new[] { GoXlrMute, args[i + 1], i + 2 < args.Length ? args[i + 2] : "toggle" };
                if (arg == "--" + GoXlrVolume && i + 2 < args.Length)
                    return new[] { GoXlrVolume, args[i + 1], args[i + 2] };
            }
            return null;
        }
    }

    internal sealed class CommandChannel : IDisposable
    {
        // Un canal par utilisateur Windows : un autre compte ne peut pas piloter l'application.
        private static readonly string PipeName = "GameAudioFollow.Commands." + Environment.UserDomainName + "." + Environment.UserName;

        private readonly Func<string[], string> handler;
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        private readonly Thread thread;

        private CommandChannel(Func<string[], string> handler)
        {
            this.handler = handler;
            thread = new Thread(Serve) { IsBackground = true, Name = "GameAudioFollow.Commands" };
            thread.Start();
        }

        // Côté application : écoute les commandes. Le gestionnaire est appelé sur un thread d'arrière-plan.
        public static CommandChannel Listen(Func<string[], string> handler)
        {
            return new CommandChannel(handler);
        }

        // Côté Stream Deck : transmet la commande à l'instance déjà lancée.
        public static bool TrySend(string[] command, out string reply)
        {
            reply = null;
            try
            {
                using (var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut))
                {
                    client.Connect(3000);
                    var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
                    var reader = new StreamReader(client, Encoding.UTF8);
                    writer.WriteLine(string.Join("\t", command));
                    reply = reader.ReadLine();
                    return true;
                }
            }
            catch (Exception ex)
            {
                reply = ex.Message;
                return false;
            }
        }

        private void Serve()
        {
            while (!stop.WaitOne(0))
            {
                try
                {
                    using (var server = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1,
                               PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
                    {
                        IAsyncResult pending = server.BeginWaitForConnection(null, null);
                        if (WaitHandle.WaitAny(new[] { pending.AsyncWaitHandle, stop }) == 1)
                            return;
                        server.EndWaitForConnection(pending);
                        var reader = new StreamReader(server, Encoding.UTF8);
                        var writer = new StreamWriter(server, new UTF8Encoding(false)) { AutoFlush = true };
                        string line = reader.ReadLine();
                        string reply;
                        try
                        {
                            reply = string.IsNullOrEmpty(line) ? "Commande vide" : handler(line.Split('\t'));
                        }
                        catch (Exception ex)
                        {
                            reply = "Erreur : " + ex.Message;
                        }
                        writer.WriteLine(reply ?? "");
                        server.WaitForPipeDrain();
                    }
                }
                catch (Exception ex)
                {
                    Logger.Write("Canal de commandes : " + ex.Message);
                    if (stop.WaitOne(1000))
                        return;
                }
            }
        }

        public void Dispose()
        {
            stop.Set();
            thread.Join(2000);
        }
    }
}
