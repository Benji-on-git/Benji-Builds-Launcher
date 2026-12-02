using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using BenjiBuilds.Activators;
namespace BenjiBuilds.Launcher {
 public sealed class ActivatorState { public string PluginPath {get;set;} public string BackupPath {get;set;} }
 public sealed class ActivatorStatus { public bool Voice, Deck, Plugin, Installed, Active, Compatible, Restorable; public string Detail; }
 public static class ActivatorsLifecycle {
 static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"BenjiBuilds","Activators");
 static readonly string StatePath=Path.Combine(Root,"state.json");
 static readonly string Resources=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"resources","activators");
 static readonly string Manifest=Path.Combine(Resources,"compatibility.json");
 static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
 static bool Detected(string name) {
 foreach(var hive in new[]{Registry.CurrentUser,Registry.LocalMachine}) foreach(string branch in new[]{@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"}) {
 using(var key=hive.OpenSubKey(branch)) { if(key==null) continue; foreach(string sub in key.GetSubKeyNames()) using(var item=key.OpenSubKey(sub)) { if(item==null) continue; string n=Convert.ToString(item.GetValue("DisplayName")); if(n.Equals(name,StringComparison.OrdinalIgnoreCase)||n.StartsWith(name+" ",StringComparison.OrdinalIgnoreCase)) return true; } }
 } return false;
 }
 static bool HasExe(string vendor,string exe) { foreach(var folder in new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.LocalApplicationData}) { string p=Environment.GetFolderPath(folder); if(!String.IsNullOrEmpty(p)&&File.Exists(Path.Combine(p,vendor,exe))) return true; } return false; }
 static ActivatorState Load(){return File.Exists(StatePath)?Json.Deserialize<ActivatorState>(File.ReadAllText(StatePath)):null;}
 static void Save(ActivatorState s){Directory.CreateDirectory(Root); string t=StatePath+"."+Guid.NewGuid().ToString("N"); File.WriteAllText(t,Json.Serialize(s)); if(File.Exists(StatePath)) File.Replace(t,StatePath,null); else File.Move(t,StatePath);}
 static void Safe(string p){ for(string x=Path.GetFullPath(p);!String.IsNullOrEmpty(x);x=Path.GetDirectoryName(x)){ if((File.Exists(x)||Directory.Exists(x))&&(File.GetAttributes(x)&FileAttributes.ReparsePoint)!=0) throw new Exception("Reparse path rejected: "+x); } }
 static PluginInstallation Find(){var list=PluginDiscovery.Find(); if(list.Count!=1) throw new Exception("Expected exactly one official Voicemod plugin; found "+list.Count); return list[0];}
 static int HashState(string path){Safe(path);Safe(Path.Combine(path,"manifest.json")); var m=Json.DeserializeObject(File.ReadAllText(Manifest)) as IDictionary<string,object>; var files=(System.Collections.IList)m["files"]; int original=0,modified=0; foreach(IDictionary<string,object> f in files){string p=PackageManager.ResolveSafePath(path,(string)f["path"]);Safe(p);string h=PackageManager.ComputeSHA256(p);if(h.Equals((string)f["originalHash"],StringComparison.OrdinalIgnoreCase)) original++;else if(h.Equals((string)f["modifiedHash"],StringComparison.OrdinalIgnoreCase)) modified++;else return -1;} return original==files.Count?0:modified==files.Count?1:2;}
 static void VerifyBackup(ActivatorState s){Safe(Root);Safe(s.BackupPath); if(!Path.GetFullPath(s.BackupPath).StartsWith(Path.GetFullPath(Root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||HashState(s.BackupPath)!=0) throw new Exception("Backup verification failed.");}
 public static ActivatorStatus Inspect(){var r=new ActivatorStatus();r.Installed=File.Exists(StatePath);try{r.Voice=Detected("Voicemod")||HasExe("Voicemod Desktop","VoicemodDesktop.exe")||HasExe("Voicemod","Voicemod.exe");r.Deck=Detected("Elgato Stream Deck")||Detected("Stream Deck")||HasExe(@"Elgato\StreamDeck","StreamDeck.exe");var p=Find();r.Plugin=true;if(p.Version!="6.0.8") throw new Exception("Unsupported plugin version: "+p.Version);int h=HashState(p.Path);var s=Load();if(s!=null){if(!String.Equals(s.PluginPath,p.Path,StringComparison.OrdinalIgnoreCase))throw new Exception("Plugin location changed.");VerifyBackup(s);r.Restorable=h>=0;r.Active=h==1;r.Compatible=h==0||h==1;r.Detail=h==2?"Mixed files: deactivate to restore.":h<0?"Unknown file hashes; no changes allowed.":"Plugin 6.0.8 verified.";}else{r.Compatible=h==0;r.Detail=h==0?"Plugin 6.0.8 verified.":"Plugin already modified or incompatible; restore official files first.";}}catch(Exception e){r.Detail=e.Message;}return r;}
 static void Closed(){if(Process.GetProcessesByName("StreamDeck").Length!=0)throw new Exception("Exit Stream Deck from its system tray before continuing.");}
 public static void Install(){using(new TransactionLock(Root)){var r=Inspect();if(r.Installed||!r.Voice||!r.Deck||!r.Plugin||!r.Compatible)throw new Exception("Installation prerequisites not satisfied.");Closed();var p=Find();Safe(Root);if(!CompatibilityChecker.Check(p.Path,Manifest).Compatible)throw new Exception("Compatibility changed.");var b=BackupEngine.Create(p.Path,Manifest,Root);if(!b.Success)throw new Exception(b.Message);var s=new ActivatorState{PluginPath=p.Path,BackupPath=b.BackupPath};VerifyBackup(s);Save(s);}}
 public static void SetActive(bool active){using(new TransactionLock(Root)){var r=Inspect();if(!r.Installed||!r.Restorable||(active&&(!r.Voice||!r.Deck||!r.Compatible)))throw new Exception("Plugin or backup is not safe to modify: "+r.Detail);Closed();var s=Load();if(active){if(r.Active)return;var result=BenjiBuilds.Activators.InstallationEngine.Install(s.PluginPath,Manifest,Root,Resources);if(!result.Success)throw new Exception(result.Message);}else{var result=RollbackEngine.Restore(s.PluginPath,s.BackupPath,Manifest);if(!result.Success)throw new Exception(result.Message);}if(HashState(s.PluginPath)!=(active?1:0))throw new Exception("Final verification failed.");}}
 public static void Uninstall(){using(new TransactionLock(Root)){SetActive(false);File.Delete(StatePath);}}
 }
}
