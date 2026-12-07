using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new Bridge());
    }
}

sealed class Engine : IWaveProvider, IDisposable {
 public WaveFormat WaveFormat {get;} = new(48000,16,2);
 public readonly BufferedWaveProvider[] Inputs;
 public readonly BufferedWaveProvider Monitor;
 public readonly float[] Gain = [1f,.45f,.75f];
 public readonly bool[] Send = [true,true,true], Listen = [false,false,false];
 public readonly float[] Peaks = new float[3];
 public bool MasterMute, Duck;
 readonly object gate = new();
 readonly List<Voice> voices = new();
 public Engine(){ Inputs=[Buffer(),Buffer()]; Monitor=Buffer(); }
 BufferedWaveProvider Buffer()=>new(WaveFormat,TimeSpan.FromMilliseconds(350)){DiscardOnBufferOverflow=true,ReadFully=true};
 public void Feed(int i, ReadOnlySpan<byte> b){if(Inputs[i].BufferedBytes>WaveFormat.AverageBytesPerSecond/5) Inputs[i].ClearBuffer(); Inputs[i].AddSamples(b);}
 public void Trigger(Clip c,bool preview=false){lock(gate){var existing=voices.FirstOrDefault(v=>v.Clip.Path==c.Path && v.Preview==preview); if(existing!=null && !preview && c.Mode is "Toggle" or "Loop"){existing.Dispose();voices.Remove(existing);return;} voices.Add(new Voice(c,preview));}}
 public void StopClips(){lock(gate){foreach(var v in voices)v.Dispose();voices.Clear();}}
 public int Read(Span<byte> buffer){
  int n=buffer.Length/2; var mic=new byte[n*2];var app=new byte[n*2];Inputs[0].Read(mic);Inputs[1].Read(app);
  var m=MemoryMarshal.Cast<byte,short>(mic);var a=MemoryMarshal.Cast<byte,short>(app);var dest=MemoryMarshal.Cast<byte,short>(buffer);var head=new byte[n*2];var h=MemoryMarshal.Cast<byte,short>(head.AsSpan());var s=new float[n];var p=new float[n];
  lock(gate){foreach(var v in voices.ToArray()){var temp=new float[n];int got=v.Source.Read(temp);for(int i=0;i<got;i++)(v.Preview?p:s)[i]+=temp[i]*v.Clip.Volume/100f;if(got<n){if(v.Clip.Mode=="Loop"&&!v.Preview)v.Reader.Position=0;else{v.Dispose();voices.Remove(v);}}}}
  float micPeak=0, appPeak=0,sfxPeak=0;for(int i=0;i<n;i++){micPeak=Math.Max(micPeak,Math.Abs(m[i]/32768f));appPeak=Math.Max(appPeak,Math.Abs(a[i]/32768f));sfxPeak=Math.Max(sfxPeak,Math.Abs(s[i]));}
  float duck = Duck && micPeak > .035f ? .25f : 1f;
  float micGain = Gain[0], appGain = Gain[1] * duck, soundboardGain = Gain[2] * duck;
  Peaks[0] = micPeak * micGain;
  Peaks[1] = appPeak * appGain;
  Peaks[2] = sfxPeak * soundboardGain;
  for(int i=0;i<n;i++){float x=m[i]/32768f*micGain,y=a[i]/32768f*appGain,z=s[i]*soundboardGain;dest[i]=MasterMute?(short)0:Limit((Send[0]?x:0)+(Send[1]?y:0)+(Send[2]?z:0));h[i]=Limit((Listen[0]?x:0)+(Listen[1]?y:0)+(Listen[2]?z:0)+p[i]);}
  if(Monitor.BufferedBytes>WaveFormat.AverageBytesPerSecond/5)Monitor.ClearBuffer();Monitor.AddSamples(head);return buffer.Length;
 }
 static short Limit(float x)=>(short)(Math.Clamp(x,-1f,1f)*32767);
 public void Dispose()=>StopClips();
 sealed class Voice:IDisposable {public Clip Clip;public bool Preview;public AudioFileReader Reader;public ISampleProvider Source;public Voice(Clip c,bool preview){Clip=c;Preview=preview;Reader=new AudioFileReader(c.Path);try{Source=Reader;if(Source.WaveFormat.Channels==1)Source=new MonoToStereoSampleProvider(Source);if(Source.WaveFormat.Channels!=2)throw new Exception("Only mono or stereo clips supported.");if(Source.WaveFormat.SampleRate!=48000)Source=new WdlResamplingSampleProvider(Source,48000);}catch{Reader.Dispose();throw;}}public void Dispose()=>Reader.Dispose();}
}
sealed class Clip {public string Path{get;set;}="";public string Name{get;set;}="";public string Key{get;set;}="";public string Mode{get;set;}="Once";public int Volume{get;set;}=100;public override string ToString()=>Name;}
sealed class Settings {public string Mic{get;set;}="";public string Output{get;set;}="";public string Phones{get;set;}="";public string App{get;set;}="";public int[] Vol{get;set;}=[100,45,75];public bool[] Listen{get;set;}=[false,false,false];public bool[] Send{get;set;}=[true,true,true];public bool Duck{get;set;}public List<Clip> Clips{get;set;}=[];}
sealed partial class Bridge:Form {
 readonly MMDeviceEnumerator devices=new();readonly ComboBox mic=Combo(),output=Combo(),phones=Combo(),app=Combo();readonly TrackBar[] gains=new TrackBar[3];readonly CheckBox[] listen=new CheckBox[3],send=new CheckBox[3];readonly LevelMeter[] peaks=new LevelMeter[3];readonly CheckBox duck=new(){Text="Lower music when speaking",AutoSize=true};readonly Button start=new(){Text="Start engine",AutoSize=true};readonly Label status=new(){Text="Stopped",AutoSize=true};readonly NotifyIcon tray;readonly System.Windows.Forms.Timer timer=new(){Interval=100};readonly string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AudioBridge");Settings cfg=new();Engine? engine;WasapiRecorder? micRec,appRec;WasapiOut? mainOut,headOut;bool closing,busy;readonly Dictionary<int,Clip> hotkeys=new();
 record Device(string Id,string Name){public override string ToString()=>Name;}record Proc(int Id,string Name,string Title=""){public override string ToString()=> Id==0 ? "None" : $"{Title} ({Name}, {Id})";}
 static ComboBox Combo()
 {
     var box = new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList, Width=370, FlatStyle=FlatStyle.Flat, DrawMode=DrawMode.OwnerDrawFixed};
     box.DrawItem += (_, e) =>
     {
         e.DrawBackground();
         if (e.Index < 0) return;
         bool selected = (e.State & DrawItemState.Selected) != 0;
         using var fill = new SolidBrush(selected ? Color.FromArgb(42,68,89) : box.BackColor);
         e.Graphics.FillRectangle(fill, e.Bounds);
         TextRenderer.DrawText(e.Graphics, box.GetItemText(box.Items[e.Index]), box.Font, e.Bounds, box.ForeColor,
             TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);
         e.DrawFocusRectangle();
     };
     return box;
 }
 static FlowLayoutPanel Flow()=>new(){Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,Padding=new Padding(16)};
 static Label LabelFor(string t)=>new(){Text=t,AutoSize=true,Margin=new Padding(3,12,3,3)};
 static Button Btn(string t,Action a){var b=new Button(){Text=t,AutoSize=true};b.Click+=(_,_)=>a();return b;}
 public Bridge(){Text="AudioBridge • Live mixer";Width=850;Height=900;MinimumSize=new(680,650);Font=new Font("Segoe UI",10);BackColor=Color.FromArgb(17,23,32);ForeColor=Color.White;Directory.CreateDirectory(folder);try{cfg=JsonSerializer.Deserialize<Settings>(File.ReadAllText(Path.Combine(folder,"settings.json")))??new();}catch{}
 var tabs=new TabControl{Dock=DockStyle.Fill,DrawMode=TabDrawMode.OwnerDrawFixed,SizeMode=TabSizeMode.Fixed,ItemSize=new Size(130,34)};tabs.DrawItem+=(_,e)=>{using var fill=new SolidBrush(e.Index==tabs.SelectedIndex?Color.FromArgb(42,68,89):BackColor);e.Graphics.FillRectangle(fill,e.Bounds);TextRenderer.DrawText(e.Graphics,tabs.TabPages[e.Index].Text,Font,e.Bounds,ForeColor,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);};Controls.Add(tabs);var mix=new TabPage("Mixer");var board=new TabPage("Soundboard");var mediaTab=new TabPage("PC media");var deviceTab=new TabPage("Audio devices");tabs.TabPages.AddRange([mix,board,mediaTab,deviceTab]);BuildMediaTab(mediaTab);BuildDeviceTab(deviceTab);var f=Flow();mix.Controls.Add(f);
 for(int i=0;i<3;i++){var group=new GroupBox{Text=new[]{"Physical microphone","Application audio","Soundboard"}[i],Width=620,Height=154};var row=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=true,Padding=new Padding(8)};group.Controls.Add(row);if(i==1)row.Controls.Add(app);gains[i]=new TrackBar{Minimum=0,Maximum=150,Value=cfg.Vol[i],Width=200,TickFrequency=25};send[i]=new CheckBox{Text="Send to virtual mic",Appearance=Appearance.Button,AutoSize=true,Checked=cfg.Send[i]};listen[i]=new CheckBox{Text="Headphones",Appearance=Appearance.Button,AutoSize=true,Checked=cfg.Listen[i]};peaks[i]=new LevelMeter(group.Text);row.Controls.Add(gains[i]);row.Controls.Add(send[i]);row.Controls.Add(listen[i]);row.SetFlowBreak(listen[i],true);row.Controls.Add(peaks[i]);gains[i].ValueChanged+=(_,_)=>Apply();send[i].CheckedChanged+=(_,_)=>Apply();listen[i].CheckedChanged+=(_,_)=>Apply();f.Controls.Add(group);}
 duck.Checked=cfg.Duck;duck.CheckedChanged+=(_,_)=>Apply();f.Controls.Add(duck);f.Controls.Add(Btn("Refresh running applications",()=>{if(engine==null&&!busy)RefreshApplications();else MessageBox.Show(this,"Stop the engine before changing the application source.");}));var controls=new FlowLayoutPanel{AutoSize=true};controls.Controls.Add(start);start.Click+=async(_,_)=>{await ToggleEngine();};controls.Controls.Add(Btn("Master mute / unmute",()=>{if(engine!=null){engine.MasterMute=!engine.MasterMute;status.Text=engine.MasterMute?"Master muted":"Running";}}));controls.Controls.Add(Btn("Phone remote", OpenPhoneRemote));controls.Controls.Add(status);f.Controls.Add(controls);f.Controls.Add(LabelFor("Selected app's normal Windows playback is not silenced by monitoring controls."));
 BuildSoundboard(board);
 tray=new NotifyIcon{Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath)??SystemIcons.Application,Text="AudioBridge",Visible=true};var menu=new ContextMenuStrip();menu.Items.Add("Open",null,(_,_)=>{Show();WindowState=FormWindowState.Normal;Activate();});menu.Items.Add("Exit",null,(_,_)=>{closing=true;Close();});tray.ContextMenuStrip=menu;tray.DoubleClick+=(_,_)=>{Show();WindowState=FormWindowState.Normal;};Resize+=(_,_)=>{if(WindowState==FormWindowState.Minimized)Hide();};FormClosing+=(_,e)=>{if(!closing&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();return;}Save();Stop();DisconnectPhone();tray.Dispose();};
 ApplyTheme(this);PopulateDevices(false);RefreshApplications();Reload();timer.Tick+=(_,_)=>{for(int i=0;i<3;i++)peaks[i].UpdateLevel(engine?.Peaks[i]??0);UpdateBoardStatus();};timer.Start();Shown+=(_,_)=>RegisterKeys();}
 void ApplyTheme(Control root)
 {
     foreach (Control child in root.Controls)
     {
         child.ForeColor = Color.FromArgb(233,240,247);
         child.BackColor = child is GroupBox or TrackBar or FlowLayoutPanel && child.Parent is GroupBox
             ? Color.FromArgb(29,39,53) : BackColor;
         if (child is GroupBox) child.BackColor = Color.FromArgb(29,39,53);
         if (child is ComboBox or ListBox or TextBox or NumericUpDown) child.BackColor = Color.FromArgb(39,52,68);
         if (child is ButtonBase button)
         {
             button.FlatStyle = FlatStyle.Flat;
             button.BackColor = Color.FromArgb(39,52,68);
             button.FlatAppearance.BorderColor = Color.FromArgb(92,115,140);
             button.FlatAppearance.CheckedBackColor = Color.FromArgb(29,91,103);
         }
         ApplyTheme(child);
     }
 }
 static bool IsCablePlayback(string name) => name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase) || (name.StartsWith("Speakers (", StringComparison.OrdinalIgnoreCase) && name.Contains("VB-Audio Virtual Cable", StringComparison.OrdinalIgnoreCase));
 async Task Start(bool confirmOutput=true){if(busy)return;busy=true;start.Enabled=mic.Enabled=output.Enabled=phones.Enabled=false;try{var (m,o,h)=ReadDeviceChoices();if(confirmOutput&&!ConfirmPlayback(o))return;engine=new Engine();var e=engine;Apply();micRec=new WasapiRecorderBuilder().WithDevice(devices.GetDevice(m.Id)).WithFormat(e.WaveFormat).WithBufferLength(30).Build();micRec.DataAvailable+=(data,_,__,___)=>e.Feed(0,data);if(app.SelectedItem is Proc p&&p.Id!=0){appRec=await new WasapiRecorderBuilder().WithProcessLoopback((uint)p.Id).WithFormat(e.WaveFormat).WithBufferLength(30).BuildAsync();appRec.DataAvailable+=(data,_,__,___)=>e.Feed(1,data);}mainOut=new WasapiOut(devices.GetDevice(o.Id),AudioClientShareMode.Shared,true,50);headOut=new WasapiOut(devices.GetDevice(h.Id),AudioClientShareMode.Shared,true,50);mainOut.Init(e);headOut.Init(e.Monitor);micRec.StartRecording();appRec?.StartRecording();mainOut.Play();headOut.Play();start.Text="Stop engine";status.Text="Running";app.Enabled=false;RememberDevices();Save();}catch(Exception ex){Stop();MessageBox.Show(ex.Message,"Audio engine error");}finally{busy=false;start.Enabled=mic.Enabled=output.Enabled=phones.Enabled=true;}}
 void Stop(){foreach(var r in new[]{micRec,appRec}){try{r?.StopRecording();r?.Dispose();}catch{}}micRec=appRec=null;foreach(var o in new[]{mainOut,headOut}){try{o?.Stop();o?.Dispose();}catch{}}mainOut=headOut=null;engine?.Dispose();engine=null;start.Text="Start engine";status.Text="Stopped";app.Enabled=true;}
 void Apply(){if(engine==null)return;for(int i=0;i<3;i++){engine.Gain[i]=gains[i].Value/100f;engine.Send[i]=send[i].Checked;engine.Listen[i]=listen[i].Checked;}engine.Duck=duck.Checked;}
 void Save(){cfg.App=(app.SelectedItem as Proc)?.Name??"";cfg.Vol=gains.Select(x=>x.Value).ToArray();cfg.Listen=listen.Select(x=>x.Checked).ToArray();cfg.Send=send.Select(x=>x.Checked).ToArray();cfg.Duck=duck.Checked;var path=Path.Combine(folder,"settings.json");File.WriteAllText(path+".tmp",JsonSerializer.Serialize(cfg,new JsonSerializerOptions{WriteIndented=true}));File.Move(path+".tmp",path,true);}

 void Import()
 {
     // The Explorer-backed picker can hang inside IFileDialog.Show on this PC.
     using var dialog = new OpenFileDialog
     {
         AutoUpgradeEnabled = false,
         Multiselect = true,
         CheckFileExists = true,
         RestoreDirectory = true,
         InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
         Filter = "Audio files|*.wav;*.mp3;*.flac;*.ogg;*.m4a;*.aac;*.wma|All files|*.*"
     };
     if (dialog.ShowDialog(this) != DialogResult.OK) return;

     var added = new List<Clip>();
     var errors = new List<string>();
     foreach (string source in dialog.FileNames)
     {
         string destination = Path.Combine(folder, Guid.NewGuid() + Path.GetExtension(source));
         try
         {
             using (var reader = new AudioFileReader(source))
                 if (reader.WaveFormat.Channels is not (1 or 2))
                     throw new InvalidOperationException("Choose a mono or stereo clip.");

             File.Copy(source, destination);
             var clip = new Clip { Path = destination, Name = Path.GetFileNameWithoutExtension(source) };
             cfg.Clips.Add(clip);
             added.Add(clip);
         }
         catch (Exception ex)
         {
             errors.Add($"{Path.GetFileName(source)}: {ex.Message}");
         }
     }

     if (added.Count > 0)
     {
         try
         {
             Save();
             Reload();
         }
         catch (Exception ex)
         {
             foreach (var clip in added)
             {
                 cfg.Clips.Remove(clip);
                 try { File.Delete(clip.Path); }
                 catch (IOException) { }
                 catch (UnauthorizedAccessException) { }
             }
             errors.Add($"Couldn't save the imported sounds: {ex.Message}");
             Reload();
         }
     }
     if (errors.Count > 0)
         MessageBox.Show(this, string.Join(Environment.NewLine, errors), "Some sounds could not be imported");
 }
 void Trigger(Clip c,bool preview=false){try{if(engine==null || busy){MessageBox.Show("Start the audio engine first.");return;}engine.Trigger(c,preview);}catch(Exception e){MessageBox.Show(e.Message);}}
 [DllImport("user32.dll")]static extern bool RegisterHotKey(IntPtr h,int id,uint modifiers,uint key);
 [DllImport("user32.dll")]static extern bool UnregisterHotKey(IntPtr h,int id);
 void RegisterKeys(){foreach(int i in hotkeys.Keys)UnregisterHotKey(Handle,i);hotkeys.Clear();int id=100;foreach(var c in cfg.Clips.Where(c=>!string.IsNullOrWhiteSpace(c.Key))){try{uint mod=0x4000;var parts=c.Key.Split('+',StringSplitOptions.TrimEntries);foreach(var t in parts[..^1])mod|=t.ToLowerInvariant() switch{"ctrl" or "control"=>2u,"alt"=>1u,"shift"=>4u,"win"=>8u,_=>throw new Exception("Unknown modifier")};if(!Enum.TryParse<Keys>(parts[^1],true,out var k)||k==Keys.None)throw new Exception("Invalid key");if(!RegisterHotKey(Handle,id,mod,(uint)k))throw new Exception("Key unavailable or already registered");hotkeys[id++]=c;}catch(Exception ex){status.Text=$"Hotkey {c.Key}: {ex.Message}";}}}
 protected override void WndProc(ref Message m){if(m.Msg==0x312&&hotkeys.TryGetValue(m.WParam.ToInt32(),out var c)&&engine!=null)Trigger(c);base.WndProc(ref m);}
}

sealed class LevelMeter : Control
{
    float level = -60;
    public LevelMeter(string source)
    {
        Size = new Size(574, 26);
        DoubleBuffered = true;
        AccessibleName = source + " peak level";
    }

    public void UpdateLevel(float amplitude)
    {
        float db = Math.Clamp(20 * MathF.Log10(Math.Max(amplitude, 0.001f)), -60, 0);
        float next = Math.Max(db, level - 5);
        if (next == level) return;
        level = next;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var track = new Rectangle(0, 5, Math.Max(0, Width - 105), 16);
        using var background = new SolidBrush(Color.FromArgb(53,67,83));
        using var signal = new SolidBrush(level >= -3 ? Color.Salmon : level >= -12 ? Color.Gold : Color.MediumTurquoise);
        e.Graphics.FillRectangle(background, track);
        e.Graphics.FillRectangle(signal, new Rectangle(track.X, track.Y, (int)(track.Width * (level + 60) / 60), track.Height));
        string reading = level <= -60 ? "−∞ dBFS" : $"{level:0} dBFS";
        TextRenderer.DrawText(e.Graphics, reading, Font, new Rectangle(track.Right + 8, 0, 97, Height), ForeColor, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
    }
}