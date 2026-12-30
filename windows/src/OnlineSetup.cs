using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed class OnlineSetup : SetupForm {
    public static string Dir = Path.GetDirectoryName(Application.ExecutablePath), Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "My PCs Admin");
    public static Func<string, bool> Agree = s => MessageBox.Show(s, "PopIn Online Access", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
    public static Action<string> Browse = Install.Browse; public static int CheckSeconds = 45;
    public static string Name_ = "MyPCsOnlineAccess"; // also known to the PopIn window
    const string On_ = "Turn on", Off_ = "Turn off";
    // Below the part that is greyed out while working, so it can always be read and pressed.
    readonly Label ask = new Label { AutoSize = true, MaximumSize = new Size(Ui.Px(430), 0), Margin = new Padding(Ui.Px(3), 0, Ui.Px(3), Ui.Px(8)) };
    readonly Button again = new Button { Text = "Open the Tailscale page again", AutoSize = true, Padding = new Padding(Ui.Px(14), Ui.Px(4), Ui.Px(14), Ui.Px(4)), Margin = new Padding(Ui.Px(3), 0, 0, 0) };
    readonly FlowLayoutPanel bottom = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(Ui.Px(24), 0, Ui.Px(24), Ui.Px(18)), Visible = false };
    readonly OneCopy one; string page; volatile bool busy, closing;

    public OnlineSetup(string start = "", OneCopy copy = null) : base("PopIn Online Access", "Gives this PC a free https address, so you can reach your PCs from your phone and other houses. It uses Tailscale, free for personal use. Only this PC needs it, and this PC has to stay on.") {
        one = copy; bottom.Controls.Add(ask); bottom.Controls.Add(again); Controls.Add(bottom); again.Click += (s, e) => Browse(page);
        Button(On_, () => {
            HidePage(); if (!Tailscale.Installed) { ShowPage("https://tailscale.com/download/windows", ""); throw new Exception("Tailscale is not on this PC yet. Its download page just opened: install it, sign in with a free account, then press Turn on again."); }
            return Work(TurnOn);
        });
        Button(Off_, () => { HidePage(); return Work(step => { var unsure = Tailscale.Unsure(); Tailscale.Off(); Save(""); return "Off. Your PCs can only be reached from inside this house." + (unsure == "" ? "" : "\n\n" + unsure); }); }, false);
        Shown += (s, e) => { Front(); Press(start == "/on" ? On_ : start == "/off" ? Off_ : ""); }; if (one != null) one.OnAsked(this, Front);
    }
    void Press(string label) { var b = Message.Parent.Controls.OfType<Button>().FirstOrDefault(x => x.Text == label); if (b != null) b.PerformClick(); }
    void Front() { if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal; Activate(); }
    void ShowPage(string url, string todo) { page = url; ask.Text = todo; ask.Visible = todo != ""; bottom.Visible = true; Browse(url); }
    void HidePage() { bottom.Visible = false; }

    /// <summary>Closing while Tailscale waits for the owner stops the waiting. Anything already being changed is finished first, out of sight, so nothing is left half done.</summary>
    protected override void OnFormClosing(FormClosingEventArgs e) {
        base.OnFormClosing(e); if (e.Cancel) return; closing = true; Tailscale.Cancel(); if (!busy || e.CloseReason != CloseReason.UserClosing) return;
        e.Cancel = true; Hide(); if (one != null) one.Dispose();
        Task.Delay(30000).ContinueWith(t => Environment.Exit(0));
    }
    Func<Action<string>, string> Work(Func<Action<string>, string> work) {
        busy = true; return step => { try { return work(step); } finally { BeginInvoke((Action)(() => ask.Visible = false)); busy = false; if (closing) BeginInvoke((Action)Close); } };
    }
    string TurnOn(Action<string> step) {
        step("Checking Tailscale..."); var address = "https://" + Tailscale.Name();
        if (!(bool)Invoke((Func<bool>)(() => !closing && Agree("Your sign-in page will be on the internet at:\n\n" + address + "\n\nThat name becomes public record. To change it, choose No and rename this PC in Tailscale first. Your PCs stay protected by your password, authenticator code and device approval.\n\nTurn it on?")))) throw new Exception("Nothing was changed.");
        step("Turning it on..."); Tailscale.On(url => { BeginInvoke((Action)(() => { if (!closing) ShowPage(url, "Tailscale opened a page in your browser. Allow HTTPS and Funnel there. This window then continues by itself."); })); step("Waiting for you..."); });
        Save(address); BeginInvoke((Action)HidePage); step("Checking that it works...");
        return (Reachable(address) ? "It works. Your address is " : "It is on, but not answering yet. New addresses can take about 10 minutes. Your address is ") + address + "\n\nOpen it on your phone, and type it into PopIn User Setup at your other houses. It is also shown on the admin page, under Users.";
    }
    static void Save(string address) { Environment.SetEnvironmentVariable("DATA_DIR", Data); Install.Run(Path.Combine(Dir, "node.exe"), "\"" + Path.Combine(Dir, @"src\main.js") + "\" online-address " + address); }
    bool Reachable(string address) {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
        for (var end = DateTime.UtcNow.AddSeconds(CheckSeconds); DateTime.UtcNow < end && !closing; Thread.Sleep(3000))
            try { var r = (HttpWebRequest)WebRequest.Create(address + "/"); r.Timeout = 10000; using (var s = new StreamReader(r.GetResponse().GetResponseStream())) if (s.ReadToEnd().Contains("<title>PopIn</title>")) return true; } catch (WebException) { }
        return false;
    }
    [STAThread] static void Main(string[] args) {
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        var one = OneCopy.Start(Name_); if (one == null) { OneCopy.Wake(Name_); return; }
        using (one) Application.Run(new OnlineSetup(args.Length > 0 ? args[0].ToLowerInvariant() : "", one));
    }
}
