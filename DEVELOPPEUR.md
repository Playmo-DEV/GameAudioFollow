# GameAudioFollow – guide développeur

Ce dossier contient tout le nécessaire pour reprendre l'application : le code source, l'installateur prêt à l'emploi, les scripts de compilation et les bancs de test. Le fonctionnement détaillé (API Windows, règles, potards GoXLR…) est dans [README.md](README.md). Ce guide explique comment travailler dessus.

## 1. En deux minutes

| Je veux… | Commande |
|---|---|
| Installer l'application telle quelle | `installateur\GameAudioFollow-Setup-*.exe` |
| Compiler l'application et l'installateur | `build.bat` → `bin\GameAudioFollow.exe` et `bin\GameAudioFollow-Setup.exe` |
| Préparer ce qu'on envoie à un testeur | `powershell -ExecutionPolicy Bypass -File package.ps1` → `dist\` |
| Compiler les bancs de test | `powershell -ExecutionPolicy Bypass -File tests.ps1` → `test\out\` |
| Lancer un banc | `powershell -ExecutionPolicy Bypass -File tests.ps1 -Run VolumeTest` |
| Refaire le pack développeur | `powershell -ExecutionPolicy Bypass -File tools\package-sources.ps1` |
| Diagnostic en lecture seule | `bin\GameAudioFollow.exe --diag "%USERPROFILE%\Desktop\diag.txt"` |

## 2. Prérequis

- **Windows 10 (1803+) ou Windows 11.**
- **Aucun SDK à installer.** La compilation utilise le compilateur C# fourni avec Windows : `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`, avec .NET Framework 4.8.
  - Conséquence : ce compilateur ne connaît que **C# 5**. Pas de `$"..."`, `?.`, `nameof`, `=>` sur les membres, initialiseurs de propriétés automatiques, `out var` ou tuples.
  - Pour passer à du C# moderne, on peut créer un projet SDK (`<TargetFramework>net48</TargetFramework>`, plus `UseWindowsForms`) et l'ouvrir dans Visual Studio ou Rider, en reprenant les références et ressources listées dans `build.bat`.
- **Éditeur** : n'importe lequel (VS Code, Visual Studio, Notepad++…).
- **Antivirus.** Bitdefender (Advanced Threat Defense) a pris un outil fraîchement compilé pour un malware, puis a bloqué et annulé des fichiers. **Mettez le dossier du projet en exception** avant de compiler.
- **Contrôle intelligent des applications** (Windows 11) : il bloque les exe non signés sans possibilité de contournement. Il faut le désactiver, ou signer les exe (voir § 9).

## 3. Arborescence

```
build.bat              compile l'appli (bin\GameAudioFollow.exe) puis l'installateur qui l'embarque
package.ps1            build + dist\GameAudioFollow-Setup-<version>.exe + zip testeur (avec LISEZ-MOI)
tests.ps1              compile les bancs de test dans test\out
tools\make-icon.ps1    dessine le logo (res\app.ico), en PowerShell pur
tools\package-sources.ps1  fabrique ce pack développeur
dist-files\LISEZ-MOI.txt   mode d'emploi destiné au testeur (inclus dans le zip testeur)
res\                   logo (app.ico + aperçus)
setup\Setup.cs         installateur / désinstalleur (un seul exe, sans droits admin)
src\
  Program.cs           point d'entrée : instance unique, options de ligne de commande
  AssemblyInfo.cs      version de l'appli
  app.manifest         asInvoker, Windows 10/11, DPI
  Diagnostics.cs       rapport --diag (lecture seule)
  Interop\             COM : Core Audio (documenté), AudioPolicyConfig et PolicyConfig (non documentés), Win32
  Audio\AudioDevices.cs   sorties, entrées, sessions, volume par session
  Games\GameDetector.cs   reconnaissance des jeux (Steam, Epic, GOG, listes)
  GoXlr\GoXlrClient.cs    lecture de GoXLR Utility (canal nommé) : potards, profils, routage
  GoXlr\GoXlrControl.cs   commandes à GoXLR Utility (sur action de l'utilisateur) + lancement du démon
  Core\
    Config.cs          configuration et état (JSON), stockage, journal
    Sources.cs         sources audio, modes Automatique / Non géré / Manuel, entrées écoutées, potard
    DestinationRules.cs  règles "sortie Windows => sortie"
    RoutingEngine.cs   moteur : thread MTA, réconciliation toutes les 2 s et à chaque changement de périphérique
    VolumeBridge.cs    potards GoXLR -> volumes Windows des applis hors GoXLR (thread à ~10 Hz)
    Commands.cs        commandes Stream Deck (--toggle / --set) et canal vers l'instance lancée
  UI\MainForm.cs       interface WinForms (en-tête, navigation, cartes, pages) + icône de notification
  UI\Theme.cs          thème clair / sombre : palettes, rôles visuels (ThemeRole), menus, barre de titre
  UI\ThemedControls.cs interrupteur (ToggleSwitch) et bouton de navigation (NavButton)
  UI\MainForm.GoXlr.cs sous-onglet Réglages et routage de la page GoXLR (partie de MainForm)
  UI\MainForm.Console.cs, GoXlrConsoleView.cs   console GoXLR dessinée (GetStatus toutes les 80 ms, page visible seulement)
  UI\MainForm.Mixer.cs, MainForm.Samples.cs     sous-onglets Mixer et Samples
  UI\MainForm.Cards.cs, SoundCardView.cs        page Cartes son
  UI\MainForm.Manual.cs   bloc « Contrôle manuel » de la page Sources audio
  UI\Slider.cs, TabStrip.cs, Glass.cs   contrôles dessinés (curseur, onglets, fond)
  GoXlr\GoXlrDevice.cs    état complet de la GoXLR (console, mixer, samples)
  Audio\SoundCards.cs, VoicemeeterRemote.cs, SonarClient.cs, AppTakeover.cs   cartes son
  Audio\SoundConverter.cs conversion des sons (Media Foundation, WAV 48 kHz 16 bits)
  Audio\SessionWatcher.cs notification d'ouverture d'une application (réveille VolumeBridge)
test\                  bancs de test (sources .cs ; les exe vont dans test\out)
```

## 4. Comment ça s'articule

```
UI (MainForm, thread STA)
  ├─ RoutingEngine (thread MTA) ── toutes les 2 s + notifications Windows (30 ms d'anti-rebond)
  │     1. lit la sortie Windows par défaut (jamais modifiée)
  │     2. calcule un plan par source : Manuel > Automatique (règles) > Non géré
  │     3. applique : SetPersistedDefaultAudioEndpoint (applis), "Écouter ce périphérique" (Elgato)
  │     4. publie un EngineSnapshot (UI) et une ProcessMap (pont des volumes)
  ├─ VolumeBridge (thread MTA, ~10 Hz) ── GoXLR Utility (GetStatus) -> ISimpleAudioVolume des sessions hors GoXLR
  └─ CommandChannel (named pipe) ── reçoit --toggle / --set du Stream Deck
```

La configuration appartient à l'UI. À chaque changement, `PushConfig()` l'enregistre, puis en envoie une **copie** au moteur (`UpdateConfig`) et au pont (`Update`). Les threads ne partagent jamais l'objet de configuration.

Le code contient aussi un mode intégré (`MainForm.CreateEmbedded`), prévu pour afficher l'interface dans une autre application. Il ne sert pas dans l'application autonome.

## 5. API Windows non documentées (à manipuler avec soin)

| Usage | Interface | Détail vérifié |
|---|---|---|
| Sortie par application | `Windows.Media.Internal.AudioPolicyConfig` | IID `ab3d4648-…` (21H2+) ou `2a59116d-…` (1803-21H1). Slots vtable : Set = 25, Get = 26. L'identifiant de sortie doit être `\\?\SWD#MMDEVAPI#{id}#{e6327cad-dcec-4949-ae8a-991e976a79d2}`. **E_INVALIDARG tant que le processus n'a pas de session audio.** |
| « Écouter ce périphérique » | `IPolicyConfig` (CLSID `870AF99C-…`, IID `F8679F50-…`) | Get = slot 11, Set = slot 12, signature **à 4 arguments** `(id, BOOL fxStore, PROPERTYKEY*, PROPVARIANT*)`. La signature à 3 arguments d'EarTrumpet ne fonctionne pas. Propriétés `{24dbb0fc-9311-4b3d-9cf0-18ff155639d4},0` = sortie (VT_LPWSTR, vide = défaut) et `,1` = écoute active (VT_BOOL). Le changement s'applique en coupant puis en réactivant l'écoute. |
| Session d'écoute | identifiant de session | `…\svchost.exe%b{GUID de l'entrée}` : permet de rattacher une session svchost à son entrée. |

**Règles du projet** :
- l'application n'écrit **que des sorties** (Render) ;
- elle ne modifie **jamais** la sortie par défaut de Windows ;
- elle ne touche jamais à un micro ou un casque-micro (`AudioDeviceInfo.IsMicrophone`) ;
- elle n'appelle jamais `ClearAllPersistedApplicationDefaultEndpoints` ni `SetDefaultEndpoint` ;
- le pont des volumes ne fait que **lire** GoXLR Utility (`GetStatus`). Une commande GoXLR (`GoXlrControl`) ne part que sur un clic de la page GoXLR ou une touche Stream Deck `--goxlr-*`. Seule exception : la **mémoire des potards** (`Core\FaderMemory.cs`, option `GoXlrFaderMemory`) envoie `SetVolume` pour les canaux des potards A à D quand la sortie Windows par défaut change (toutes les sorties GoXLR comptent pour une seule, « casque ») ;
- GoXLR Utility n'est jamais lancé si l'application officielle GoXLR tourne.

## 6. Données et options

**Fichiers** dans `%APPDATA%\GameAudioFollow\` :

| Fichier | Contenu |
|---|---|
| `config.json` | réglages |
| `state.json` | réglages d'origine des applis et des écoutes |
| `volumes.json` | volumes d'origine (pont GoXLR) |
| `potards.json` | position des potards retenue pour chaque sortie Windows (mémoire des potards) |
| `log.txt` | journal |

Les anciennes configurations sont migrées au chargement : voir `[OnDeserializing]` / `[OnDeserialized]` et `SourceConfig.AddMissingDefaults`. **Tout nouveau champ doit avoir une valeur par défaut** dans `ApplyDefaults()` ou être complété dans `AddMissingDefaults`.

**Options de l'application** :

| Option | Effet |
|---|---|
| `--minimized` | démarre réduite (utilisé par le démarrage avec Windows) |
| `--diag <fichier>` | rapport en lecture seule, plus la réponse brute de GoXLR Utility à côté |
| `--restore` | rétablit tout ce que l'appli a changé (utilisé par le désinstalleur) |
| `--toggle <source>`, `--set <source> <sortie\|auto\|off>`, `--toggle-music` | commandes Stream Deck |

**Options de l'installateur** :

| Option | Effet |
|---|---|
| `/silent` | installation sans fenêtre |
| `Desinstaller.exe /uninstall [/silent]` | désinstallation |

## 7. Tests

Les bancs sont de petits programmes : `tests.ps1` les compile dans `test\out`. Ils redirigent les réglages vers `test\out\appdata` (le vrai `%APPDATA%` n'est pas touché), coupent le suivi des jeux, et **remettent en état** ce qu'ils modifient.

| Banc | Vérifie | Dépend du PC |
|---|---|---|
| `SourcesTest` | sources Manuel / Automatique / Non géré, sortie absente, restauration | 2 noms de sortie en arguments |
| `FeatureTest` | écoute Elgato + commandes Stream Deck via le vrai exe | « Sonar - Media », « Sonar - Chat », entrée « HD60 » |
| `ModeTest` | sortie Windows = déclencheur global, micro et sorties par défaut intacts | « Sonar - Gaming/Media/Chat », « HD60 » |
| `VolumeTest` | potards GoXLR avec un **faux GoXLR Utility** (même canal, même trame, même JSON) | « Sonar - Media », « Sonar - Chat » |
| `MigrationTest` | conversion d'une config 0.5 en config actuelle | aucun |
| `FaderMemoryTest` | mémoire des potards par sortie (logique pure) | aucun |
| `GoXlrTest` | lecture de l'état GoXLR Utility (potards, profils, routes) et JSON exact des commandes | aucun |
| `UiShot` | capture de chaque page (clair et sombre) dans `test\out\shots`, aucune erreur d'interface, aucun réglage changé en ouvrant les pages (lecture seule) | aucun |
| `ListenProbe` / `ListenTest` | sondes de « Écouter ce périphérique » (modifie puis remet l'entrée) | nom d'une entrée non-micro |
| `RouteProbe` / `VolProbe` | sondes du routage et du volume de session | « Sonar - Media » |

Les noms viennent du PC d'origine (SteelSeries Sonar + Elgato HD60 X). Sur un autre PC, remplacez-les par vos sorties et par une entrée qui **n'est pas un micro** (carte d'acquisition). Les chaînes sont en tête de chaque banc.

Faux processus :
- `fakeapp.exe` ouvre une sortie audio sans jouer ;
- `fakeplayer.exe` joue du **silence** en boucle. Il rouvre son flux toutes les 3 s, car l'ancienne API waveOut ne suit pas un changement de sortie à chaud.

## 8. Sortir une nouvelle version

Le numéro de version est à changer à **cinq** endroits :

1. `src\AssemblyInfo.cs` (3 attributs) ;
2. `setup\Setup.cs` : les 3 attributs, `DisplayVersion` et `RegistryVersion` ;
3. le titre dans `src\UI\MainForm.cs` (`GameAudioFollow x.y bêta`) ;
4. `$version` dans `package.ps1` ;
5. l'en-tête de `dist-files\LISEZ-MOI.txt`.

Lancez ensuite `package.ps1`. Vérifiez enfin : `Setup /silent`, la version installée, `--diag`, puis `Desinstaller.exe /uninstall /silent`.

Encodages :
- `.cs` en UTF-8 (compilés avec `/codepage:65001`) ;
- `.bat` en ASCII avec fins de ligne CRLF ;
- `.ps1` en UTF-8 **avec BOM** (sinon PowerShell 5.1 abîme les accents).

## 9. État actuel et pistes

**Testé** : routage par application, modes, écoute Elgato, commandes Stream Deck, installateur, affichage de toutes les pages en clair et en sombre avec une vraie GoXLR.

**Pas encore testé en usage réel (0.8)** : commandes envoyées à la GoXLR depuis la Console et le Mixer, ajout de samples, Voicemeeter, SteelSeries Sonar.

**Bon à savoir** :
- Le pont des potards a besoin de **GoXLR Utility** : l'application officielle GoXLR n'expose pas les potards.
- En cas d'écart de lecture, `GameAudioFollow-goxlr-status.json` (rapport de diagnostic) montre la réponse brute de GoXLR Utility. Ce fichier contient le numéro de série de l'appareil : ne pas le publier.
- Thème : tout contrôle ajouté reçoit les couleurs via `Theme.Apply` ; donner un rôle (`Theme.Role(control, ThemeRole.Muted)`…) plutôt qu'une couleur fixe. Une couleur d'état (vert, orange…) se lit dans `Theme.Current`.
**Limites connues** :
- certaines anciennes applis ne changent de sortie qu'au redémarrage (indiqué par « N'a pas suivi ») ;
- l'écoute Elgato est coupée environ 0,3 s à chaque changement de sortie.

**Pistes** :
- **Signer les exe** (certificat de signature de code OV, ou Artifact Signing pour une entreprise) pour passer le Contrôle intelligent des applications et les antivirus.
- **WebSocket de GoXLR Utility** (`/api/websocket`, correctifs JSON Patch) pour être notifié des potards au lieu de les lire 10 fois par seconde.
- **Version centralisée** : un seul fichier de version lu par `build.bat`.
- **Projet SDK** (C# moderne) et vrais tests unitaires pour la logique pure : `DestinationResolver`, `SourceMatcher`, `GoXlrConnection.Parse`, migrations.
