using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;

namespace TillerApp
{
    /// <summary>
    /// Tiny localisation helper: English (default and fallback), French, German, Italian, Spanish, Russian.
    /// English and French are below; the other languages are in Loc.Translations.cs.
    /// XAML: Text="{Binding [Key], Source={x:Static local:Loc.Instance}}" updates live on language change.
    /// Code: Loc.T("Key") / Loc.F("Key", args).
    /// </summary>
    public sealed partial class Loc : INotifyPropertyChanged
    {
        /// <summary>Languages offered (same as the website), each named in its own language.</summary>
        public static readonly (string Code, string Name, string Culture)[] Languages =
        {
            ("en", "English", "en-GB"),
            ("fr", "Français", "fr-CH"),
            ("de", "Deutsch", "de-CH"),
            ("it", "Italiano", "it-CH"),
            ("es", "Español", "es-ES"),
            ("ru", "Русский", "ru-RU"),
        };

        public static Loc Instance { get; } = new Loc();
        public static string Lang { get; private set; } = "en";
        public static CultureInfo Culture { get; private set; } = new CultureInfo("en-GB");

        public event PropertyChangedEventHandler PropertyChanged;

        static readonly Dictionary<string, (string En, string Fr)> S = new Dictionary<string, (string, string)>
        {
            ["Start"] = ("Start", "Démarrer"),
            ["Stop"] = ("Stop", "Arrêter"),
            ["NoTimer"] = ("No timer running", "Aucun minuteur en cours"),
            ["Searching"] = ("Looking for the Tiller…", "Recherche du Tiller…"),
            ["Connected"] = ("Tiller connected", "Tiller connecté"),
            ["Disconnected"] = ("Tiller not detected — plug it in", "Tiller non détecté — branche-le"),
            ["Projects"] = ("Projects", "Projets"),
            ["NewProject"] = ("New project", "Nouveau projet"),
            ["NoProjects"] = ("No projects yet. Click + to create one.", "Aucun projet pour l'instant. Clique sur + pour en créer un."),
            ["SelectProject"] = ("Select a project to see its time entries.", "Sélectionne un projet pour voir ses temps."),
            ["RenameProject"] = ("Rename project", "Renommer le projet"),
            ["DeleteProject"] = ("Delete project", "Supprimer le projet"),
            ["NoEntries"] = ("No time on this project yet. Turn the Tiller and tap to start.",
                             "Pas encore de temps sur ce projet. Tourne le Tiller et tape pour démarrer."),
            ["DeleteEntry"] = ("Delete this entry", "Supprimer cette saisie"),
            ["Cancel"] = ("Cancel", "Annuler"),
            ["OK"] = ("OK", "OK"),
            ["Create"] = ("Create", "Créer"),
            ["Rename"] = ("Rename", "Renommer"),
            ["Delete"] = ("Delete", "Supprimer"),
            ["Language"] = ("Language", "Langue"),
            ["NoEntriesShort"] = ("No entries", "Aucune saisie"),
            ["TotalFmt"] = ("{0} in total · {1} entries", "{0} au total · {1} saisie(s)"),
            ["RunningShort"] = ("running", "en cours"),
            ["RunningFmt"] = ("Running · {0}", "En cours · {0}"),
            ["NoSelectionTitle"] = ("No project selected", "Aucun projet sélectionné"),
            ["NoSelectionMsg"] = ("Pick a project in the list first.", "Choisis d'abord un projet dans la liste."),
            ["DeleteProjectTitle"] = ("Delete “{0}”?", "Supprimer « {0} » ?"),
            ["DeleteProjectMsg"] = ("The project and its {0} entries will be permanently deleted.",
                                    "Le projet et ses {0} saisie(s) seront effacés définitivement."),
            ["DeleteEntryTitle"] = ("Delete this entry?", "Supprimer cette saisie ?"),
            ["AlreadyRunning"] = ("Tiller Reborn is already running: look in the notification area, bottom right.",
                                  "Tiller Reborn tourne déjà : regarde dans la zone de notification, en bas à droite."),
            ["LoadError"] = ("The data file could not be read ({0}).\nA copy was kept here:\n{1}",
                             "Le fichier de données n'a pas pu être lu ({0}).\nUne copie a été gardée ici :\n{1}"),
            ["TrayOpen"] = ("Open", "Ouvrir"),
            ["TrayStop"] = ("Stop timer", "Arrêter le minuteur"),
            ["TrayQuit"] = ("Quit", "Quitter"),
            ["TimerStarted"] = ("Timer started", "Minuteur lancé"),
            ["StoppedFmt"] = ("Stopped — {0}", "Arrêté — {0}"),
            ["DiscardedFmt"] = ("Not saved — under {0} s", "Pas enregistré — moins de {0} s"),
            ["NoProjectsDial"] = ("No projects", "Aucun projet"),
            ["CreateInApp"] = ("Create a project in the app", "Crée un projet dans l'app"),
            ["Timer"] = ("Timer", "Minuteur"),
            ["DialRunningFmt"] = ("● Running  {0}", "● En cours  {0}"),
            ["TapToStart"] = ("Tap to start", "Tape pour démarrer"),
            ["Settings"] = ("Settings", "Réglages"),
            ["TapToOpen"] = ("Tap to open", "Tape pour ouvrir"),
            ["SetRotation"] = ("Rotation", "Rotation"),
            ["SetRotationTitle"] = ("Rotation sensitivity", "Sensibilité de rotation"),
            ["SetMinEntry"] = ("Minimum time", "Durée minimale"),
            ["SetMinEntryTitle"] = ("Don't save entries under", "Ne pas enregistrer sous"),
            ["PerTurnFmt"] = ("{0} per turn", "{0} par tour"),
            ["SecondsFmt"] = ("{0} s", "{0} s"),
            ["SetTapTitle"] = ("Tap: minimum press", "Tap : appui minimum"),
            ["SetTapNote"] = ("Higher = brushing the Tiller won't start a timer, but taps must last longer.",
                              "Plus haut = effleurer le Tiller ne démarre plus de timer, mais le tap doit durer plus longtemps."),
            ["MsFmt"] = ("{0} ms", "{0} ms"),
            ["Off"] = ("Off", "Désactivé"),
            ["OpenApp"] = ("Open app", "Ouvrir l'app"),
            ["Close"] = ("Close", "Fermer"),
            ["TapToClose"] = ("Tap to close", "Tape pour fermer"),
            ["AdjustHint"] = ("Turn to adjust · tap to save", "Tourne pour régler · tape pour valider"),
            ["Saved"] = ("Saved", "Enregistré"),
            ["SavedFmt"] = ("{0}: {1}", "{0} : {1}"),
            ["NavTimer"] = ("Timer", "Minuteur"),
            ["NavStats"] = ("Statistics", "Statistiques"),
            ["QuickStart"] = ("Start a project", "Lancer un projet"),
            ["Today"] = ("Today", "Aujourd'hui"),
            ["TodayTotalFmt"] = ("{0} tracked today", "{0} aujourd'hui"),
            ["NothingToday"] = ("Nothing tracked today yet. Turn the Tiller or click a project above.",
                                "Rien aujourd'hui pour l'instant. Tourne le Tiller ou clique sur un projet ci-dessus."),
            ["ThisWeek"] = ("This week", "Cette semaine"),
            ["ThisMonth"] = ("This month", "Ce mois-ci"),
            ["DailyAverage"] = ("Daily average", "Moyenne par jour"),
            ["DailyAverageHint"] = ("on days you worked", "les jours travaillés"),
            ["TopProject"] = ("Top project", "Projet n°1"),
            ["NoData"] = ("No time tracked in this period yet.", "Aucun temps sur cette période."),
            ["Period7"] = ("7 days", "7 jours"),
            ["Period30"] = ("30 days", "30 jours"),
            ["Period365"] = ("12 months", "12 mois"),
            ["PeriodAll"] = ("All time", "Tout"),
            ["ChartByProject"] = ("Time per project", "Temps par projet"),
            ["ChartByWeekday"] = ("By day of the week", "Par jour de la semaine"),
            ["ChartHistory"] = ("History", "Historique"),
            ["WeekdayTipFmt"] = ("{0}: {1} in total · {2} on average", "{0} : {1} au total · {2} en moyenne"),
            ["DayTipFmt"] = ("{0}: {1}", "{0} : {1}"),
            ["EditProject"] = ("Edit project", "Modifier le projet"),
            ["NotePlaceholder"] = ("Comment", "Commentaire"),
            ["MoveUp"] = ("Move up", "Monter"),
            ["MoveDown"] = ("Move down", "Descendre"),
            ["Save"] = ("Save", "Enregistrer"),
            ["EditEntry"] = ("Edit times and comment", "Modifier les heures et le commentaire"),
            ["EditEntryTitle"] = ("Edit entry", "Modifier la saisie"),
            ["EntryStart"] = ("Start", "Début"),
            ["EntryEnd"] = ("End", "Fin"),
            ["StopTimerAt"] = ("Stop the timer at", "Arrêter le timer à"),
            ["EditBadTime"] = ("Pick a date and type a time like 14:30.", "Choisis une date et tape une heure comme 14:30."),
            ["EditInFuture"] = ("The times can't be in the future.", "Les heures ne peuvent pas être dans le futur."),
            ["EditEndBeforeStart"] = ("The end must be after the start.", "La fin doit être après le début."),
            ["EditTooShortFmt"] = ("The entry must last at least {0} s (minimum time, see Settings).",
                                   "La saisie doit durer au moins {0} s (durée minimale, voir Réglages)."),
            ["EditOverlapFmt"] = ("This overlaps another entry: {0}, {1} → {2}.", "Ça chevauche une autre saisie : {0}, {1} → {2}."),
            ["Color"] = ("Colour", "Couleur"),
            ["SettingsTiller"] = ("Tiller", "Tiller"),
            ["SettingsTillerNote"] = ("Also adjustable from the Tiller itself: dial > ⚙ Settings.",
                                      "Aussi réglable depuis le Tiller : cadran > ⚙ Réglages."),
            ["LanguageHint"] = ("Language of the app and of the dial.", "Langue de l'app et du cadran."),
            ["StartWithWindows"] = ("Start with Windows", "Démarrer avec Windows"),
            ["StartWithWindowsHint"] = ("Launch Tiller in the notification area when you sign in.",
                                        "Lance Tiller dans la zone de notification à l'ouverture de session."),
            ["About"] = ("About", "À propos"),
            ["AboutText"] = ("A new companion app for the discontinued Tiller time tracker. Open source, MIT licence.",
                             "Une nouvelle app compagnon pour le time tracker Tiller, discontinué. Open source, licence MIT."),
            ["VersionFmt"] = ("Version {0}", "Version {0}"),
            ["OpenGitHub"] = ("View on GitHub", "Voir sur GitHub"),
            ["Updates"] = ("Updates", "Mises à jour"),
            ["AutoUpdateHint"] = ("Check GitHub for new versions automatically.",
                                  "Vérifier automatiquement les nouvelles versions sur GitHub."),
            ["UpdNotChecked"] = ("Not checked yet.", "Pas encore vérifié."),
            ["UpdDevBuild"] = ("Development build: no automatic checks.", "Version de développement : pas de vérification automatique."),
            ["UpdChecking"] = ("Checking for updates…", "Recherche de mises à jour…"),
            ["UpdUpToDate"] = ("Tiller Reborn is up to date.", "Tiller Reborn est à jour."),
            ["UpdAvailableFmt"] = ("Version {0} is available.", "La version {0} est disponible."),
            ["UpdDownloadingFmt"] = ("Downloading version {0}… {1}%", "Téléchargement de la version {0}… {1} %"),
            ["UpdCheckFailedFmt"] = ("Could not check for updates: {0}", "Impossible de vérifier les mises à jour : {0}"),
            ["UpdFailedFmt"] = ("The update failed: {0}", "La mise à jour a échoué : {0}"),
            ["UpdCheck"] = ("Check now", "Vérifier"),
            ["UpdInstall"] = ("Update and restart", "Mettre à jour et redémarrer"),
            ["UpdOpenPage"] = ("Open download page", "Ouvrir la page de téléchargement"),
            ["WhatsNew"] = ("What's new", "Nouveautés"),
            ["UpdBalloonTitleFmt"] = ("Tiller Reborn {0} is available", "Tiller Reborn {0} est disponible"),
            ["UpdBalloonText"] = ("Click here to update.", "Clique ici pour mettre à jour."),
            ["TrayUpdateFmt"] = ("Update to {0}", "Mettre à jour vers {0}"),
            ["TapToOpenApp"] = ("Tap to open the app", "Tape pour ouvrir l'app"),
            // folders
            ["NewFolder"] = ("New folder", "Nouveau dossier"),
            ["EditFolder"] = ("Edit folder", "Modifier le dossier"),
            ["ParentFolder"] = ("Folder", "Dossier"),
            ["NoFolder"] = ("No folder", "Aucun dossier"),
            ["DeleteFolderMsg"] = ("The folder will be deleted. Its {0} project(s) move out of it and keep all their time.",
                                   "Le dossier sera supprimé. Ses {0} projet(s) en sortent et gardent tout leur temps."),
            ["FolderHintFmt"] = ("{0} projects · tap to open", "{0} projet(s) · tape pour ouvrir"),
            ["Back"] = ("Back", "Retour"),
            ["TapToGoBack"] = ("Tap to go back", "Tape pour revenir"),
            ["EmptyFolder"] = ("Empty folder — add projects in the app", "Dossier vide — ajoute des projets dans l'app"),
            ["InsightShareFmt"] = ("{0}% of your time this week", "{0} % de ton temps cette semaine"),
            ["InsightNothingWeek"] = ("Nothing tracked this week", "Rien d'enregistré cette semaine"),
            ["FolderTotalFmt"] = ("{0} in total · {1} project(s) · {2} entries", "{0} au total · {1} projet(s) · {2} saisie(s)"),
            ["FolderCountFmt"] = ("{0} project(s)", "{0} projet(s)"),
            ["NoEntriesFolder"] = ("No time in this folder yet. Its total is the sum of its projects.",
                                   "Pas encore de temps dans ce dossier. Son total est la somme de ses projets."),
            ["GroupProjects"] = ("Projects", "Projets"),
            ["GroupFolders"] = ("Folders", "Dossiers"),
            // account and sync
            ["Account"] = ("Account and sync", "Compte et synchronisation"),
            ["AccountHint"] = ("Optional. Sign in to sync your projects and times between your computers and the website. Without an account, everything stays on this PC.",
                               "Facultatif. Connecte-toi pour synchroniser tes projets et tes temps entre tes ordinateurs et le site. Sans compte, tout reste sur ce PC."),
            ["Email"] = ("Email", "Email"),
            ["Password"] = ("Password", "Mot de passe"),
            ["SignIn"] = ("Sign in", "Se connecter"),
            ["SigningIn"] = ("Signing in…", "Connexion…"),
            ["CreateAccount"] = ("Create an account", "Créer un compte"),
            ["Advanced"] = ("Advanced", "Avancé"),
            ["ServerUrlHint"] = ("Server address. Leave empty for the official server.", "Adresse du serveur. Laisse vide pour le serveur officiel."),
            ["SignInBadCredentials"] = ("Wrong email or password.", "Email ou mot de passe incorrect."),
            ["SignInNotVerified"] = ("Confirm your email address first: open the link in the email you received.",
                                     "Confirme d'abord ton adresse : ouvre le lien de l'email que tu as reçu."),
            ["SignInOffline"] = ("The server could not be reached. Check your connection or the server address.",
                                 "Impossible de joindre le serveur. Vérifie ta connexion ou l'adresse du serveur."),
            ["SignedInFmt"] = ("Signed in as {0}", "Compte : {0}"),
            ["SyncNow"] = ("Sync now", "Synchroniser"),
            ["SyncInProgress"] = ("Syncing…", "Synchronisation…"),
            ["SyncNever"] = ("Not synced yet.", "Pas encore synchronisé."),
            ["SyncLastFmt"] = ("Last sync: {0}", "Dernière synchro : {0}"),
            ["SyncOffline"] = ("Server unreachable. Retrying automatically.", "Serveur injoignable. Nouvel essai automatique."),
            ["SyncExpired"] = ("No active subscription: sync is paused. Subscribe on the website to resume it. Your data stays on this PC.",
                               "Pas d'abonnement actif : la synchro est en pause. Abonne-toi sur le site pour la réactiver. Tes données restent sur ce PC."),
            ["SyncSignedOut"] = ("The session was closed. Sign in again to sync.", "La session a été fermée. Reconnecte-toi pour synchroniser."),
            ["SyncFailedFmt"] = ("Sync failed: {0}", "La synchro a échoué : {0}"),
            ["SignInInsecureServer"] = ("The server address must start with https://.",
                                        "L'adresse du serveur doit commencer par https://."),
            ["SyncThrottled"] = ("Too many requests: the server asked to wait. Retrying automatically.",
                                 "Trop de demandes : le serveur demande d'attendre. Nouvel essai automatique."),
            ["SyncQuota"] = ("Your account has reached its storage limit. Write to tiller@novamisoft.ch.",
                             "Ton compte a atteint sa limite de stockage. Écris à tiller@novamisoft.ch."),
            ["SignInTooManyAttempts"] = ("Too many wrong passwords: sign-in is paused for 15 minutes. You can also reset your password on the website.",
                                         "Trop de mots de passe incorrects : la connexion est bloquée 15 minutes. Tu peux aussi réinitialiser ton mot de passe sur le site."),
            ["SignOut"] = ("Sign out", "Se déconnecter"),
            ["ManageAccount"] = ("Manage account", "Gérer mon compte"),
            ["PlanTrialFmt"] = ("Free trial until {0}", "Essai gratuit jusqu'au {0}"),
            ["PlanActiveFmt"] = ("Subscription active · renews on {0}", "Abonnement actif · renouvellement le {0}"),
            ["PlanCancelsFmt"] = ("Subscription active until {0}, then cancelled", "Abonnement actif jusqu'au {0}, puis résilié"),
            ["PlanPastDue"] = ("Payment pending: update your card on the website.", "Paiement en attente : mets à jour ta carte sur le site."),
            ["PlanNone"] = ("No active subscription: sync is paused.", "Pas d'abonnement actif : la synchro est en pause."),
            ["PlanAdmin"] = ("Admin account: full access, no subscription needed.", "Compte admin : accès complet, sans abonnement."),
            ["ServerFmt"] = ("Server: {0}", "Serveur : {0}"),
        };

        public string this[string key] => T(key);

        public static string T(string key)
        {
            if (!S.TryGetValue(key, out var v)) return key;
            if (Lang == "en") return v.En;
            if (Lang == "fr") return v.Fr;
            return Extra.TryGetValue(Lang, out var texts) && texts.TryGetValue(key, out var text) ? text : v.En;
        }

        public static string F(string key, params object[] args) =>
            string.Format(Culture, T(key), args);

        public static void SetLanguage(string lang)
        {
            var l = Languages.FirstOrDefault(x => x.Code == lang);
            if (l.Code == null) l = Languages[0]; // unknown -> English
            Lang = l.Code;
            Culture = new CultureInfo(l.Culture);
            Instance.PropertyChanged?.Invoke(Instance, new PropertyChangedEventArgs("Item[]"));
        }
    }
}
