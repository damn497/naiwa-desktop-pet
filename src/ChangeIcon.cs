using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace NaiWaIcon
{
    static class Program
    {
        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int wEventId, int uFlags, IntPtr dwItem1, IntPtr dwItem2);

        [STAThread]
        static void Main()
        {
            try
            {
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                string icoPath = Path.Combine(docs, "奶蛙图标.ico");
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream s = asm.GetManifestResourceStream("NaiWaIcon.frog.ico"))
                using (FileStream fs = new FileStream(icoPath, FileMode.Create))
                {
                    byte[] buf = new byte[8192];
                    int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0) fs.Write(buf, 0, n);
                }

                List<string> folders = new List<string>();
                folders.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
                folders.Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
                folders.Add(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu));
                folders.Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu));
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                folders.Add(Path.Combine(appData, @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"));

                int changed = 0;
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                dynamic shell = Activator.CreateInstance(shellType);

                foreach (string folder in folders)
                {
                    if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) continue;
                    string[] files;
                    try { files = Directory.GetFiles(folder, "*.*", SearchOption.AllDirectories); }
                    catch { continue; }

                    foreach (string file in files)
                    {
                        string ext = Path.GetExtension(file).ToLowerInvariant();
                        string name = Path.GetFileNameWithoutExtension(file);
                        try
                        {
                            if (ext == ".lnk")
                            {
                                dynamic lnk = shell.CreateShortcut(file);
                                string target = (string)(lnk.TargetPath ?? "");
                                string args = (string)(lnk.Arguments ?? "");
                                string hay = (name + " " + target + " " + args).ToLowerInvariant();
                                if (hay.Contains("muse"))
                                {
                                    lnk.IconLocation = icoPath + ",0";
                                    lnk.Save();
                                    changed++;
                                }
                            }
                            else if (ext == ".url")
                            {
                                string text = File.ReadAllText(file);
                                if (name.ToLowerInvariant().Contains("muse") ||
                                    text.ToLowerInvariant().Contains("muse"))
                                {
                                    List<string> lines = new List<string>();
                                    bool hasIcon = false, hasIndex = false;
                                    foreach (string line in text.Split(new string[] { "\r\n", "\n" }, StringSplitOptions.None))
                                    {
                                        if (line.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase))
                                        { lines.Add("IconFile=" + icoPath); hasIcon = true; }
                                        else if (line.StartsWith("IconIndex=", StringComparison.OrdinalIgnoreCase))
                                        { lines.Add("IconIndex=0"); hasIndex = true; }
                                        else lines.Add(line);
                                    }
                                    if (!hasIcon) lines.Add("IconFile=" + icoPath);
                                    if (!hasIndex) lines.Add("IconIndex=0");
                                    File.WriteAllText(file, string.Join("\r\n", lines.ToArray()), Encoding.Default);
                                    changed++;
                                }
                            }
                        }
                        catch { /* skip shortcuts we cannot touch */ }
                    }
                }

                SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); // SHCNE_ASSOCCHANGED

                if (changed > 0)
                    MessageBox.Show("换好啦！已经把 " + changed + " 个快捷方式的封面换成奶蛙了。\n如果桌面上没马上变，刷新一下桌面就好。",
                        "奶蛙", MessageBoxButtons.OK, MessageBoxIcon.Information);
                else
                    MessageBox.Show("没找到名字或地址里带 Muse 的快捷方式。\n你把桌面上那个快捷方式的名字告诉我，我再帮你调整。",
                        "奶蛙", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                MessageBox.Show("出了点小问题：" + ex.Message, "奶蛙",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
