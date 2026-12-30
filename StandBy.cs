// Standing by (the Director, 2026-12-28: "Kill support for PB/Spotify/Recording on local machine for now, assume always
// from VM moving forward"). Initia names one computer the music host (its src/musichost.js). Every other computer's poll
// comes back with standby = the host's name, and here the app follows: Lore's recorder (ears) and the Pocket Bard driver
// are off, nothing is captured for Discord, and the tray says who does it. Lore's face, the Codex mod updates, the
// Stream Deck keys and "Next track" keep working: those only ask Initia. When a poll comes back without standby
// (Settings > Computers in Initia, "Sound and recording only on ..." unticked), everything starts again by itself.
// On the host itself Initia may send launch = ["pb"]: Lore needs Pocket Bard and it's closed, so it's opened.
using System;
using System.Collections.Generic;
using System.Diagnostics;

partial class BardApp {
  string standby; // the music host's name while this computer stands by, else null
  bool StandingBy { get { return standby != null; } }
  DateTime launchedPb = DateTime.MinValue;

  // The music host's name in a poll reply, or null. Pure, for tests.
  public static string StandbyFrom(Dictionary<string, object> r) {
    string host = r != null && r.ContainsKey("standby") ? Initia.S(r, "standby") : null;
    return string.IsNullOrWhiteSpace(host) ? null : host;
  }

  void SyncStandby(Dictionary<string, object> r) {
    string host = StandbyFrom(r);
    if (host == standby) return;
    bool was = StandingBy;
    standby = host;
    Ears.Blocked = host != null;
    if (host != null) {
      if (was) return; // another computer took over as host: still standing by
      Log("Standing by: " + host + " plays the music and records. This computer's recorder and Pocket Bard driver are off.");
      Ears.Stop();
      Ears.State = "standing by";
      now = null; pbReadFails = 0;
    } else {
      Log("This computer may play music and record again.");
      lastRead = DateTime.MinValue;
      Supervisor.StartAll(); // brings back the modules that were off
    }
  }

  // Pocket Bard closed on the host when Lore needs it: open it, at most once a minute.
  void LaunchWanted(Dictionary<string, object> r, bool pbOpen) {
    if (StandingBy || pbOpen || !Wants(r, "pb") || (DateTime.Now - launchedPb).TotalSeconds < 60) return;
    launchedPb = DateTime.Now;
    try {
      // The Store build is started by its app id: Windows refuses to run its .exe from the WindowsApps folder.
      Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + PbAppId) { UseShellExecute = true });
      Log("Opening Pocket Bard: Lore asked for it.");
    } catch (Exception e) { Log("Couldn't open Pocket Bard: " + e.Message); }
  }
  const string PbAppId = "PocketBardLLC.PocketBard_7b2c6x31sh5cc!Pocketbard";

  public static bool Wants(Dictionary<string, object> r, string what) {
    var list = r != null && r.ContainsKey("launch") ? r["launch"] as System.Collections.IEnumerable : null;
    if (list == null || list is string) return false;
    foreach (var x in list) if (string.Equals(x as string, what, StringComparison.Ordinal)) return true;
    return false;
  }
}
