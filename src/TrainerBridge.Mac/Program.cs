using AppKit;
using TrainerBridge.Mac.Ui;

NSApplication.Init();
var app = NSApplication.SharedApplication;
var appDelegate = new AppDelegate();
app.Delegate = appDelegate;
app.Run();
GC.KeepAlive(appDelegate);
