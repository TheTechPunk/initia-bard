// Lore's tray: "Go back to Initia Bard" (Migration.Rollback), only on a PC that was moved over from Initia Bard.
using System;
using System.Diagnostics;
using System.Windows.Forms;

partial class BardApp {
  void AddRollbackMenu(ContextMenuStrip menu) {
    if (!Brand.IsLore) return;
    var rec = Migration.ReadRecord(Setup.Home);
    if (rec == null || string.IsNullOrEmpty(rec.oldExe) || !System.IO.File.Exists(rec.oldExe)) return;
    menu.Items.Add("Go back to Initia Bard...", null, delegate {
      if (MessageBox.Show("Go back to Initia Bard on this PC? Lore quits, your settings and pairing move back, and Initia Bard starts. " +
        "This PC then stays on Initia Bard until you run InitiaBard.exe --migrate-to-lore.", "Lore", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
      try { Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--back-to-initia-bard") { UseShellExecute = false }); }
      catch (Exception e) { MessageBox.Show("Couldn't start the switch back: " + e.Message, "Lore"); return; }
      Log("Going back to Initia Bard.");
      tray.Visible = false; timer.Stop(); StopDeck(); Ears.Stop(); ExitThread();
    });
  }
}
