using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using GameAudioFollow.Core;
using GameAudioFollow.Interop;
using GameAudioFollow.UI;

namespace GameAudioFollow
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            int diag = Array.FindIndex(args, a => string.Equals(a, "--diag", StringComparison.OrdinalIgnoreCase));
            if (diag >= 0)
            {
                string output = diag + 1 < args.Length ? args[diag + 1] : System.IO.Path.Combine(Storage.Directory, "diagnostic.txt");
                // Le diagnostic est en LECTURE SEULE et s'exécute sur un thread MTA comme le moteur.
                var thread = new Thread(() => Diagnostics.Run(output));
                thread.SetApartmentState(ApartmentState.MTA);
                thread.Start();
                thread.Join();
                return 0;
            }

            if (args.Any(a => string.Equals(a, "--restore", StringComparison.OrdinalIgnoreCase)))
                return RestoreOriginals();

            string[] command = Commands.Extract(args);
            bool firstInstance;
            using (var mutex = new Mutex(true, @"Local\GameAudioFollow.SingleInstance", out firstInstance))
            {
                if (!firstInstance)
                {
                    if (command != null)
                    {
                        // Touche Stream Deck : on transmet la commande à l'instance déjà lancée, sans fenêtre.
                        string reply;
                        return CommandChannel.TrySend(command, out reply) ? 0 : 1;
                    }
                    // Centre PC contient le même moteur et prend le même verrou : jamais deux moteurs à la fois.
                    bool centrePc = IsRunning("CentrePC") && !IsRunning("GameAudioFollow");
                    MessageBox.Show(centrePc
                            ? "Centre PC est ouvert et s'occupe déjà du son : les deux applications ne peuvent pas tourner en même temps.\n\n" +
                              "Pour utiliser GameAudioFollow à la place : dans Centre PC, Paramètres > Fonctions et disposition, " +
                              "coupe les fonctions audio et redémarre Centre PC. Puis relance GameAudioFollow."
                            : "GameAudioFollow est déjà en cours d'exécution (voir la zone de notification).",
                        "GameAudioFollow", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }
                NativeMethods.SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                bool minimized = command != null || args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
                Application.Run(new MainForm(minimized, command));
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        // Une autre instance que celle-ci porte ce nom de processus.
        private static bool IsRunning(string name)
        {
            bool found = false;
            int self = System.Diagnostics.Process.GetCurrentProcess().Id;
            foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcessesByName(name))
            {
                found |= p.Id != self;
                p.Dispose();
            }
            return found;
        }

        // Utilisé par le désinstalleur : une passe du moteur avec le suivi coupé rétablit le réglage
        // d'origine des jeux ouverts. Renvoie le nombre de réglages qui n'ont pas pu être rétablis
        // (jeux fermés ou sans audio ouvert à ce moment-là).
        private static int RestoreOriginals()
        {
            RoutingState state = Storage.Load<RoutingState>(Storage.StatePath) ?? new RoutingState();
            VolumeState volumes = Storage.Load<VolumeState>(Storage.VolumesPath) ?? new VolumeState();
            if (state.Originals.Count == 0 && state.OriginalListens.Count == 0 && volumes.Originals.Count == 0)
                return 0;
            AppConfig config = Storage.Load<AppConfig>(Storage.ConfigPath) ?? new AppConfig();
            // Tout repasse en automatique sans suivi : chaque réglage modifié par l'application est rétabli.
            config.Enabled = false;
            foreach (SourceConfig source in config.Sources)
                source.Manual = false;
            var done = new ManualResetEvent(false);
            var engine = new RoutingEngine(config, state);
            engine.SnapshotReady += s => done.Set();
            engine.Start();
            done.WaitOne(15000);
            ProcessMap map = engine.Map;
            engine.Dispose();
            // Volumes réglés par les potards GoXLR (côté enceintes) : rendus à leur valeur d'origine.
            int volumesLeft = 0;
            var restore = new Thread(() => volumesLeft = VolumeBridge.RestoreAll(map));
            restore.SetApartmentState(ApartmentState.MTA);
            restore.Start();
            restore.Join(10000);
            int left = state.Originals.Count + state.OriginalListens.Count + volumesLeft;
            Logger.Write("Rétablissement avant désinstallation : " + left + " réglage(s) non rétabli(s).");
            return left;
        }
    }
}
