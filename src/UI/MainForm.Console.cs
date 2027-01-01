using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using GameAudioFollow.Core;
using GameAudioFollow.GoXlr;

namespace GameAudioFollow.UI
{
    // Page « Console GoXLR » : la GoXLR dessinée et interactive, suivie en temps réel (lecture de l'état de
    // GoXLR Utility toutes les 80 ms, seulement quand la page est affichée).
    internal sealed partial class MainForm
    {
        private GoXlrConsoleView consoleView;
        private Thread consoleThread;
        private volatile bool consoleRunning;
        private string consoleLastJson;
        private Control consolePage;

        private Control BuildConsoleTab()
        {
            var page = new Panel();
            consoleView = new GoXlrConsoleView { Dock = DockStyle.Fill, Font = new Font(Theme.FontText, 9f) };
            consoleView.SendCommand += (key, command, args) => SendDeviceCommand("console:" + key, command, args);
            page.Controls.Add(consoleView);
            SubHeader(page, "Ta GoXLR en direct : potards, boutons, effets et sampler suivent l'appareil en temps réel. " +
                            "Glisse un potard ou un encodeur, clique un bouton : le réglage part dans GoXLR Utility.");
            page.VisibleChanged += (s, e) => UpdateConsolePolling();
            VisibleChanged += (s, e) => UpdateConsolePolling();
            return page;
        }

        private GoXlrDevice lastDevice;

        // Commande GoXLR Utility sur action de l'utilisateur (console, samples) : dernière valeur par clé.
        private void SendDeviceCommand(string key, string command, params object[] args)
        {
            GoXlrDevice d = lastDevice;
            if (d == null || !d.Connected)
                return;
            Logger.Write("GoXLR : " + command + " " + string.Join(" ", Array.ConvertAll(args, a => Convert.ToString(a))));
            QueueMixer(key, GoXlrControl.CommandJson(d.Serial, command, args));
        }

        // Sous-onglet : description seule (le titre « GoXLR » est celui de la page).
        private static void SubHeader(Control page, string description)
        {
            Label text = Theme.Role(new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(0, Theme.Dp(4), 0, Theme.Dp(10)),
                Text = description
            }, ThemeRole.Muted);
            WrapToWidth(page, text, Theme.Dp(24));
            page.Controls.Add(text);
        }

        // Une seule catégorie « GoXLR » : Console, Mixer, Samples et Réglages en sous-onglets.
        private Control BuildGoXlrHub()
        {
            var hub = new Panel();
            var body = new Panel { Dock = DockStyle.Fill };
            var strip = new TabStrip();
            var subPages = new[] { consolePage, mixerPage, samplesPage, goXlrPage };
            foreach (string title in new[] { "Console", "Mixer", "Samples", "Réglages et routage" })
                strip.AddTab(title);
            for (int i = 0; i < subPages.Length; i++)
            {
                subPages[i].Dock = DockStyle.Fill;
                subPages[i].Visible = i == 0;
                body.Controls.Add(subPages[i]);
            }
            strip.SelectedIndexChanged += (s, e) =>
            {
                for (int i = 0; i < subPages.Length; i++)
                    subPages[i].Visible = i == strip.SelectedIndex;
            };
            hub.Controls.Add(body);
            hub.Controls.Add(Spacer(8));
            hub.Controls.Add(strip);
            PageHeader(hub, "GoXLR", null);
            return hub;
        }

        private void UpdateConsolePolling()
        {
            bool wanted = ((consolePage != null && consolePage.Visible) || (samplesPage != null && samplesPage.Visible)) && Visible && !IsDisposed;
            if (wanted && !consoleRunning)
            {
                consoleRunning = true;
                consoleLastJson = null;
                consoleThread = new Thread(ConsoleLoop) { IsBackground = true, Name = "GameAudioFollow.ConsoleGoXlr" };
                consoleThread.Start();
            }
            else if (!wanted)
                consoleRunning = false;
        }

        private void ConsoleLoop()
        {
            using (var connection = new GoXlrConnection())
            {
                while (consoleRunning)
                {
                    int wait = 80;
                    GoXlrDevice device = null;
                    try
                    {
                        string json = connection.Send("\"GetStatus\"");
                        if (json != consoleLastJson)
                        {
                            consoleLastJson = json;
                            device = GoXlrDevice.Parse(json);
                        }
                    }
                    catch (Exception)
                    {
                        consoleLastJson = null;
                        device = new GoXlrDevice { Error = GoXlrConnection.OfficialAppRunning()
                            ? "L'application officielle GoXLR tourne : la console a besoin de GoXLR Utility"
                            : "GoXLR Utility injoignable : est-il lancé ?" };
                        wait = 1500;
                    }
                    if (device != null)
                    {
                        GoXlrDevice shown = device;
                        InvokeSafe(() =>
                        {
                            lastDevice = shown;
                            if (consoleView != null && !consoleView.IsDisposed)
                                consoleView.Device = shown;
                            ShowSamples(shown);
                        });
                    }
                    Thread.Sleep(wait);
                }
            }
        }
    }
}
