// BJTU campus auto login. Build with build.ps1; .NET Framework 4.8 / Windows 10+.
// No credentials in source. HTTPS only; Windows certificate verification remains enabled.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

static class Campus {
    public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BJTUAutoLogin");
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("BJTUAutoLogin.v1");
    const string Host = "login.bjtu.edu.cn";
    static readonly string StartupLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup),"BJTUAutoLogin.lnk");
    public static volatile bool Stop, Paused;
    public static volatile string State = "等待检查校园网";
    public static DateTime NextLogin = DateTime.MinValue;
    public static int Failures;
    static string lastLog = "";
    static readonly object Gate = new object();
    // Used only by --self-test to verify reconnect behavior without network login.
    static Func<IPAddress,int,string,string> TestTransport;
    static bool Testing;
    public static string Serialize(object o) { return Json.Serialize(o); }
    public static Dictionary<string, object> Parse(string s) {
        int a=s.IndexOf('{'), b=s.LastIndexOf('}');
        if(a<0 || b<a) throw new FormatException("认证接口未返回 JSON");
        return Json.Deserialize<Dictionary<string,object>>(s.Substring(a,b-a+1));
    }
    public static string Get(Dictionary<string,object> d,string k) { object v; return d.TryGetValue(k,out v)&&v!=null?Convert.ToString(v):""; }
    public static bool Success(Dictionary<string,object> d) { string v=Get(d,"result"); return v=="1"||v=="ok"; }
    public static void SaveCredentials(string account,string password) {
        if(!Regex.IsMatch(account,@"^\d{8}$")||String.IsNullOrEmpty(password)) throw new Exception("请填写八位学号及密码");
        byte[] raw=Encoding.UTF8.GetBytes(Serialize(new {account=account,password=password}));
        try { File.WriteAllBytes(Path.Combine(Root,"credentials.bin"),ProtectedData.Protect(raw,Entropy,DataProtectionScope.CurrentUser)); }
        finally { Array.Clear(raw,0,raw.Length); }
        NextLogin=DateTime.MinValue; Failures=0;
    }
    static Dictionary<string,object> Credentials() {
        byte[] raw=ProtectedData.Unprotect(File.ReadAllBytes(Path.Combine(Root,"credentials.bin")),Entropy,DataProtectionScope.CurrentUser);
        try { return Json.Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(raw)); }
        finally { Array.Clear(raw,0,raw.Length); }
    }
    public static bool StartupEnabled() {
        return File.Exists(StartupLink);
    }
    public static void SetStartup(bool enabled) {
        if(!enabled) { File.Delete(StartupLink); return; }
        object shell=null,link=null;
        try {
            Type type=Type.GetTypeFromProgID("WScript.Shell"); shell=Activator.CreateInstance(type);
            link=type.InvokeMember("CreateShortcut",System.Reflection.BindingFlags.InvokeMethod,null,shell,new object[]{StartupLink});
            Type lt=link.GetType();
            lt.InvokeMember("TargetPath",System.Reflection.BindingFlags.SetProperty,null,link,new object[]{Application.ExecutablePath});
            lt.InvokeMember("Arguments",System.Reflection.BindingFlags.SetProperty,null,link,new object[]{"--background"});
            lt.InvokeMember("WorkingDirectory",System.Reflection.BindingFlags.SetProperty,null,link,new object[]{Root});
            lt.InvokeMember("Description",System.Reflection.BindingFlags.SetProperty,null,link,new object[]{"BJTU campus network auto login"});
            lt.InvokeMember("Save",System.Reflection.BindingFlags.InvokeMethod,null,link,null);
        } finally { if(link!=null) Marshal.FinalReleaseComObject(link); if(shell!=null) Marshal.FinalReleaseComObject(shell); }
    }
    public static void Log(string state) {
        State=state;
        if(Testing) return;
        lock(Gate) {
            if(lastLog==state) return;
            lastLog=state;
            try {
                string p=Path.Combine(Root,"status.log");
                if(File.Exists(p)&&new FileInfo(p).Length>262144) File.WriteAllText(p,"");
                File.AppendAllText(p,DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+" "+state+Environment.NewLine,Encoding.UTF8);
            } catch { }
        }
    }
    // The physical Wi-Fi IPv4 is rediscovered every cycle. Never use a TUN address
    // or the userip from an old portal URL.
    public static IPAddress CampusAddress() {
        foreach(var n in NetworkInterface.GetAllNetworkInterfaces()) {
            if(n.OperationalStatus!=OperationalStatus.Up || n.NetworkInterfaceType!=NetworkInterfaceType.Wireless80211) continue;
            foreach(var a in n.GetIPProperties().UnicastAddresses) {
                byte[] b=a.Address.GetAddressBytes();
                if(b.Length==4 && b[0]==10 && (b[1]==60||b[1]==61)) return a.Address;
            }
        }
        return null;
    }
    public static string Request(IPAddress local,int port,string path) {
        if(TestTransport!=null) return TestTransport(local,port,path);
        var req=(HttpWebRequest)WebRequest.Create("https://"+Host+(port==443?"":":"+port)+path);
        req.Proxy=null; req.AllowAutoRedirect=false; req.Timeout=8000; req.ReadWriteTimeout=8000;
        req.UserAgent="Mozilla/5.0 BJTUAutoLogin/1.0";
        req.Referer="https://"+Host+"/a79.htm";
        req.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
        req.KeepAlive=false;
        // Avoid system HTTP proxy and bind each connection to the actual Wi-Fi IP.
        // TLS still validates login.bjtu.edu.cn against the Windows trust store.
        req.ServicePoint.BindIPEndPointDelegate=delegate(ServicePoint sp,IPEndPoint remote,int retry) { return new IPEndPoint(local,0); };
        using(var response=(HttpWebResponse)req.GetResponse()) {
            if(response.StatusCode!=HttpStatusCode.OK) throw new IOException("认证接口返回非 200 状态");
            using(var input=response.GetResponseStream()) using(var reader=new StreamReader(input,Encoding.GetEncoding("GB18030"))) return reader.ReadToEnd();
        }
    }
    public static Dictionary<string,object> Status(IPAddress ip) { return Parse(Request(ip,443,"/drcom/chkstatus?callback=dr1002")); }
    static string Query(Dictionary<string,string> data) { return String.Join("&",data.Select(p=>Uri.EscapeDataString(p.Key)+"="+Uri.EscapeDataString(p.Value))); }
    static Dictionary<string,object> Login(IPAddress ip) {
        var c=Testing?new Dictionary<string,object>{{"account","00000000"},{"password","test-only"}}:Credentials();
        var data=new Dictionary<string,string> {
            {"callback","dr1003"},{"login_method","1"},{"user_account",Get(c,"account")},
            {"user_password",Get(c,"password")},{"wlan_user_ip",ip.ToString()},
            {"wlan_user_ipv6",""},{"wlan_user_mac","000000000000"},{"wlan_ac_ip",""},
            {"wlan_ac_name",""},{"jsVersion","4.2.1"},{"terminal_type","1"},{"lang","zh-cn"},
            {"v",new Random().Next(1000,9999).ToString()}
        };
        // The school's own a41.js declares HTTPS port 802 and this portal path.
        return Parse(Request(ip,802,"/eportal/portal/login?"+Query(data)));
    }
    public static void Cycle(IPAddress testAddress=null) {
        if(Paused) { Log("自动重连已暂停"); return; }
        IPAddress ip=testAddress??CampusAddress();
        if(ip==null) { Wlan.TryCampusConnect(); Log("等待校园 Wi-Fi（校外不提交账号密码）"); return; }
        try {
            // Authenticated server identity and a real Dr.COM status are required
            // before credentials are ever transmitted.
            var s=Status(ip);
            if(Success(s)) { Failures=0; NextLogin=DateTime.MinValue; Log("校园网已登录"); return; }
            if(Get(s,"result")!="0") { Log("校园网状态未知，稍后重试"); return; }
            if(!Testing&&!File.Exists(Path.Combine(Root,"credentials.bin"))) { Log("请打开控制窗口设置校园网账号密码"); return; }
            if(DateTime.UtcNow<NextLogin) return;
            Log("检测到掉线，正在认证校园网…");
            Failures++;
            NextLogin=DateTime.UtcNow.AddSeconds(Failures>=5?1800:Math.Min(300,30*(1<<Math.Min(Failures-1,3))));
            var result=Login(ip);
            // A successful login response is checked against actual status again.
            if(Success(Status(ip))) { Failures=0; NextLogin=DateTime.MinValue; Log("校园网已登录"); return; }
            string msg=Get(result,"msg")+Get(result,"ret_code");
            bool credentialError=Regex.IsMatch(msg,"password|密码|账号|账户|欠费|余额|验证码|captcha|强度",RegexOptions.IgnoreCase);
            int seconds=credentialError||Failures>=5?1800:Math.Min(300,30*(1<<Math.Min(Failures-1,3)));
            NextLogin=DateTime.UtcNow.AddSeconds(seconds);
            // Raw responses and exception URLs may contain secrets; never log them.
            Log(credentialError?"认证被拒绝，请检查账号、密码或缴费；已暂停重试 30 分钟":"认证暂未成功，将延时重试（连续 5 次失败后暂停 30 分钟）");
        } catch(CryptographicException) { NextLogin=DateTime.UtcNow.AddMinutes(30); Log("本机加密凭据无法读取，请重新保存密码"); }
        catch(WebException e) { Log(e.Status==WebExceptionStatus.TrustFailure||e.Status==WebExceptionStatus.SecureChannelFailure?"学校 HTTPS 证书验证失败，请检查系统时间和证书":"暂时无法直连认证服务器，15 秒后检查"); }
        catch { Log("网络检查暂未完成，15 秒后重试"); }
    }
    public static void Worker() { while(!Stop) { Cycle(); for(int i=0;i<30&&!Stop;i++) Thread.Sleep(500); } }
    [STAThread] public static int Main(string[] args) {
        if(!args.Contains("--self-test")) Directory.CreateDirectory(Root);
        ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        try {
            if(args.Contains("--provision")) { var c=Json.Deserialize<Dictionary<string,object>>(Console.In.ReadToEnd()); SaveCredentials(Get(c,"account"),Get(c,"password")); return 0; }
            if(args.Contains("--install")) { SetStartup(true); return StartupEnabled()?0:2; }
            if(args.Contains("--remove-startup")) { SetStartup(false); return 0; }
            if(args.Contains("--check")) {
                var ip=CampusAddress();
                var s=ip==null?new Dictionary<string,object>():Status(ip);
                File.WriteAllText(Path.Combine(Root,"diagnostic.json"),Serialize(new { wifi_ip=ip==null?"":ip.ToString(),online=Success(s),startup=StartupEnabled(),credentials=File.Exists(Path.Combine(Root,"credentials.bin")),tls="Windows verified",tun_changed=false }),Encoding.UTF8);
                return ip!=null&&Success(s)?0:3;
            }
            if(args.Contains("--once")) { Cycle(); return State.Contains("已登录")?0:3; }
            if(args.Contains("--self-test")) {
                if(!Success(Parse("dr1002({\"result\":1});"))||Success(Parse("{\"result\":0}"))) return 4;
                if(Uri.EscapeDataString("a@b&+?#")!="a%40b%26%2B%3F%23") return 5;
                byte[] t=Encoding.UTF8.GetBytes("test-only");
                byte[] p=ProtectedData.Protect(t,Entropy,DataProtectionScope.CurrentUser);
                if(Encoding.UTF8.GetString(ProtectedData.Unprotect(p,Entropy,DataProtectionScope.CurrentUser))!="test-only") return 6;
                int attempts=0,checks=0;
                TestTransport=delegate(IPAddress local,int port,string path) {
                    if(port==802) {attempts++; return "{\"result\":1}";}
                    checks++; return checks==1?"{\"result\":0}":"{\"result\":1}";
                };
                // Simulated authentication does not access any local credential file.
                Testing=true;
                {
                    Cycle(IPAddress.Parse("10.60.1.2"));
                    if(attempts!=1 || !State.Contains("已登录")) return 7;
                    TestTransport=delegate(IPAddress local,int port,string path) {
                        if(port==802) {attempts++; return "{\"result\":0,\"msg\":\"password error\"}";}
                        return "{\"result\":0}";
                    };
                    NextLogin=DateTime.MinValue; Cycle(IPAddress.Parse("10.60.1.2"));
                    if(attempts!=2 || NextLogin<DateTime.UtcNow.AddMinutes(29)) return 8;
                    Cycle(IPAddress.Parse("10.60.1.2")); if(attempts!=2) return 9;
                    Paused=true; Cycle(IPAddress.Parse("10.60.1.2")); if(attempts!=2) return 10;
                    Paused=false;
                }
                TestTransport=null; Testing=false; Failures=0; NextLogin=DateTime.MinValue;
                return 0;
            }
            bool first;
            using(var mutex=new Mutex(true,@"Local\BJTUAutoLogin.v1",out first)) {
                if(!first) { if(!args.Contains("--background")) MessageBox.Show("校园网助手已经在运行，请点任务栏右下角的蓝色网络图标。","校园网助手"); return 0; }
                Application.Run(new ControlWindow(args.Contains("--background")));
            }
            return 0;
        } catch(Exception error) {
            if(args.Contains("--check")) File.WriteAllText(Path.Combine(Root,"diagnostic.json"),Serialize(new {error=error.GetType().Name, detail=error.Message, inner=error.InnerException==null?"":error.InnerException.Message}),Encoding.UTF8);
            if(args.Length==0) MessageBox.Show("启动未完成，请把此文件夹放在可写目录后重试。","校园网助手"); return 1;
        }
    }
}

// Native WLAN: ask Windows to join an EXISTING campus profile only when the
// interface is disconnected. Never switch away from an active hotspot/home Wi-Fi.
static class Wlan {
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct Info {
        public Guid guid;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string desc;
        public int state;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct Profile {
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string name;
        public uint flags;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct Connect {
        public int mode; [MarshalAs(UnmanagedType.LPWStr)] public string profile;
        public IntPtr ssid,bssid; public int bssType; public uint flags;
    }
    [DllImport("wlanapi.dll")] static extern uint WlanOpenHandle(uint v,IntPtr r,out uint negotiated,out IntPtr h);
    [DllImport("wlanapi.dll")] static extern uint WlanEnumInterfaces(IntPtr h,IntPtr r,out IntPtr p);
    [DllImport("wlanapi.dll")] static extern uint WlanGetProfileList(IntPtr h,ref Guid guid,IntPtr r,out IntPtr p);
    [DllImport("wlanapi.dll")] static extern uint WlanConnect(IntPtr h,ref Guid guid,ref Connect c,IntPtr r);
    [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr p);
    [DllImport("wlanapi.dll")] static extern uint WlanCloseHandle(IntPtr h,IntPtr r);
    static DateTime next=DateTime.MinValue;
    public static void TryCampusConnect() {
        if(DateTime.UtcNow<next) return; next=DateTime.UtcNow.AddMinutes(1);
        IntPtr h=IntPtr.Zero,list=IntPtr.Zero; uint v;
        try {
            if(WlanOpenHandle(2,IntPtr.Zero,out v,out h)!=0) return;
            if(WlanEnumInterfaces(h,IntPtr.Zero,out list)!=0) return;
            for(int i=0;i<Marshal.ReadInt32(list);i++) {
                Info info=(Info)Marshal.PtrToStructure(IntPtr.Add(list,8+i*Marshal.SizeOf(typeof(Info))),typeof(Info));
                if(info.state!=4) continue; // wlan_interface_state_disconnected
                IntPtr profiles=IntPtr.Zero;
                try {
                    if(WlanGetProfileList(h,ref info.guid,IntPtr.Zero,out profiles)!=0) continue;
                    for(int j=0;j<Marshal.ReadInt32(profiles);j++) {
                        Profile p=(Profile)Marshal.PtrToStructure(IntPtr.Add(profiles,8+j*Marshal.SizeOf(typeof(Profile))),typeof(Profile));
                        if(p.name!="web.wlan.bjtu" && p.name!="phone.wlan.bjtu") continue;
                        Connect c=new Connect {mode=0,profile=p.name,bssType=1};
                        WlanConnect(h,ref info.guid,ref c,IntPtr.Zero); break;
                    }
                } finally { if(profiles!=IntPtr.Zero) WlanFreeMemory(profiles); }
            }
        } catch { } finally { if(list!=IntPtr.Zero) WlanFreeMemory(list); if(h!=IntPtr.Zero) WlanCloseHandle(h,IntPtr.Zero); }
    }
}

class ControlWindow:Form {
    NotifyIcon tray; Label status; TextBox account,password; CheckBox startup;
    System.Windows.Forms.Timer timer; bool exiting;
    public ControlWindow(bool background) {
        Text="交大校园网助手"; ClientSize=new Size(520,330); FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=false; StartPosition=FormStartPosition.CenterScreen;
        Font=new Font("Microsoft YaHei UI",10);
        Controls.Add(new Label {Text="交大校园网助手",Font=new Font(Font.FontFamily,17,FontStyle.Bold),Location=new Point(24,18),AutoSize=true});
        status=new Label {Text=Campus.State,Location=new Point(24,62),Size=new Size(472,48)}; Controls.Add(status);
        Controls.Add(new Label {Text="学号",Location=new Point(24,120),AutoSize=true});
        account=new TextBox {Location=new Point(100,116),Size=new Size(220,28),Text=""}; Controls.Add(account);
        Controls.Add(new Label {Text="密码",Location=new Point(24,161),AutoSize=true});
        password=new TextBox {Location=new Point(100,157),Size=new Size(220,28),UseSystemPasswordChar=true};
        Controls.Add(password);
        var save=new Button {Text="保存并重试",Location=new Point(340,137),Size=new Size(145,36)};
        save.Click+=delegate {try { Campus.SaveCredentials(account.Text.Trim(),password.Text); password.Clear(); Campus.Paused=false; MessageBox.Show("已使用 Windows 本机加密保存，下次检查时自动认证。",Text); } catch {MessageBox.Show("保存失败，请检查学号、密码和文件夹写入权限。",Text);} }; Controls.Add(save);
        startup=new CheckBox {Text="登录 Windows 后自动启动",Location=new Point(24,206),AutoSize=true,Checked=Campus.StartupEnabled()};
        startup.CheckedChanged+=delegate {try {Campus.SetStartup(startup.Checked);} catch {MessageBox.Show("开机启动设置失败，请检查当前用户权限。",Text);} }; Controls.Add(startup);
        Controls.Add(new Label {Text="每 15 秒检查 · 优先直接通过 Wi-Fi 认证\n关闭窗口后继续运行；右下角托盘可暂停或退出。",Location=new Point(24,250),Size=new Size(470,55),ForeColor=Color.DimGray});
        tray=new NotifyIcon {Icon=SystemIcons.Information,Text="交大校园网助手",Visible=true};
        var menu=new ContextMenuStrip(); menu.Items.Add("打开控制窗口",null,delegate {Show();WindowState=FormWindowState.Normal;Activate();});
        menu.Items.Add("暂停 / 恢复自动重连",null,delegate {Campus.Paused=!Campus.Paused;});
        menu.Items.Add("取消开机启动",null,delegate {try { Campus.SetStartup(false); startup.Checked=false; } catch {MessageBox.Show("取消失败，请在控制窗口重试。",Text);} });
        menu.Items.Add("退出",null,delegate {exiting=true;Close();}); tray.ContextMenuStrip=menu;
        tray.DoubleClick+=delegate {Show();WindowState=FormWindowState.Normal;Activate();};
        timer=new System.Windows.Forms.Timer {Interval=1000}; timer.Tick+=delegate {status.Text=Campus.State; tray.Text="交大校园网助手 · "+(Campus.Paused?"已暂停":"运行中");}; timer.Start();
        FormClosing+=delegate(object sender,FormClosingEventArgs e) {
            if(!exiting && e.CloseReason==CloseReason.UserClosing) {e.Cancel=true;Hide();}
            else {Campus.Stop=true;timer.Stop();tray.Visible=false;tray.Dispose();}
        };
        Shown+=delegate {if(background) Hide();}; Task.Run((Action)Campus.Worker);
    }
}
