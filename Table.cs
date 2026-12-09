// Table display (the Director, 2026-12-09): the Windows machine at an in-person game runs the Discord call, the TV,
// the music and the room mic, while the Director plays from the Mac. That PC needs Lore's hands, not Lore's mouth:
// record the table (the ears), play Pocket Bard, and take music cues. Initia decides: the Director marks a paired
// computer "Table display" (Initia > Settings > Music > Computers), Initia refuses that device key everything but
// music and recording (src/bard.js tableAllows), and says role "table" on every poll. Here the app follows: Lore's face,
// chat, quick bar, undo and the local mic stay off; Pocket Bard, the ears, push cues, updates and the Stream Deck's
// music keys keep working. Unmarking the computer in Initia brings everything back on the next poll.
using System;
using System.Collections.Generic;
using System.Windows.Forms;

partial class BardApp {
  bool TableMode { get { return settings != null && settings.table; } }

  // From every poll reply: role "table" or "full". True when the role changed and the app is restarting into it.
  bool SyncTableRole(Dictionary<string, object> r) {
    if (r == null || !r.ContainsKey("role")) return false; // an older Initia: leave things as they are
    bool table = Initia.S(r, "role") == "table";
    if (table == settings.table) return false;
    var s = Setup.Load(); s.table = table; Setup.Save(s); settings = s;
    Log(table ? "Initia made this PC a table display: music and recording only. Restarting." : "Initia gave this PC the full Lore back. Restarting.");
    tray.ShowBalloonTip(5000, Brand.Name, table ? "Table display: music and recording only." : "Full Lore is back on this PC.", ToolTipIcon.Info);
    Restart();
    return true;
  }

  // The tray for a table display: the Director's chat, Ask/note, Undo, the face and the local mic are hidden.
  void TableMenu(ContextMenuStrip menu, ToolStripItem askItem, ToolStripItem undoItem) {
    if (!TableMode) return;
    foreach (ToolStripItem it in menu.Items)
      if (it == askItem || it == undoItem || it.Text == "Open chat" || it.Text == "Open Lore dashboard") it.Visible = false;
    var settingsItem = FindItem(menu.Items, "Settings") as ToolStripMenuItem;
    if (settingsItem != null)
      foreach (ToolStripItem it in settingsItem.DropDownItems)
        if (it == faceItem || it.Text == "Lore's mic (local listening)") it.Visible = false;
    menu.Items.Insert(1, new ToolStripMenuItem("Table display: music and recording only") { Enabled = false, ToolTipText = "Set in Initia > Settings > Music > Computers." });
  }

  static ToolStripItem FindItem(ToolStripItemCollection items, string text) {
    foreach (ToolStripItem it in items) if (it.Text == text) return it;
    return null;
  }
}
