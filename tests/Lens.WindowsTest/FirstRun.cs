using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Lens.Core;
using Lens.Desktop;
using Lens.Desktop.Views;
using Microsoft.Web.WebView2.Wpf;
using Win=Lens.Desktop.Platform.Windows;
using Forms=System.Windows.Forms;

internal static class FirstRun
{
    static IEnumerable<T> Elements<T>(DependencyObject parent)
    {
        if(parent is T instance)yield return instance;
        for(int n=0;n<VisualTreeHelper.GetChildrenCount(parent);n++)
        foreach(var child in Elements<T>(VisualTreeHelper.GetChild(parent,n)))yield return child;
    }
    static Button Button(Window view,string label)=>
        Elements<Button>(view).First(x=>AutomationProperties.GetName(x)==label);
    public static void Click(Window view,string label)=>Button(view,label).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    static async Task Wait(Func<bool> condition,string label)
    {
        var sw=Stopwatch.StartNew();
        while(!condition())
        {
            if(sw.Elapsed.TotalSeconds>25)throw new Exception("UI timeout: "+label);
            await Task.Delay(80);
        }
    }
    internal static async Task Run(Shell shell)
    {
        var sw=Stopwatch.StartNew();
        var browser=new BrowserWindow(shell.Space,Wire.Demo);
        try
        {
            browser.ShowInTaskbar=false;browser.ShowActivated=false;
            browser.WindowStartupLocation=WindowStartupLocation.Manual;
            browser.Left=-16000;browser.Top=-16000;
            browser.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Wait(()=>Button(browser,"영역 선택").IsEnabled,"select");
            var page=Elements<WebView2>(browser).Single().CoreWebView2;
            Click(browser,"영역 선택");
            for(int i=0;i<=100;i++)
            {
                if(await page.ExecuteScriptAsync("!!document.querySelector('[data-lens-menu]')")=="true")break;
                if(i==100)throw new Exception("picker did not start");
                await Task.Delay(70);
            }
            await page.ExecuteScriptAsync("""
            (()=>{
              const r=document.getElementById('free').getBoundingClientRect();
              for (const type of ['pointerdown','pointerup']) document.dispatchEvent(new PointerEvent(type,{clientX:r.left+4,clientY:r.top+4}));
              document.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter'}));
            })()
            """);
            await Wait(()=>Application.Current.Windows.OfType<EditorWindow>().Any(e=>e.IsVisible),"editor");
            var modal=Application.Current.Windows.OfType<EditorWindow>().Single(e=>e.IsVisible);
            await UiTest.Shot(modal,"preview");
            var count=shell.Space.Widgets.Count();
            Click(modal,"바탕화면에 추가");
            await Wait(()=>shell.Space.Widgets.Count()==count+1,"save");
            var widget=shell.Space.Widgets.Last();
            if(sw.Elapsed.TotalMinutes>=1||shell.Space.Last(widget.Id).Last==null)
                throw new Exception("first widget missing or too slow");
            Console.WriteLine($"First-widget scripted input: {sw.Elapsed.TotalSeconds:F1}s");
            var tile=Application.Current.Windows.OfType<WidgetWindow>().Single(v=>v.WidgetId==widget.Id);
            var hwnd=new WindowInteropHelper(tile).EnsureHandle();
            foreach(var monitor in Forms.Screen.AllScreens)
            {
                var origin=monitor.WorkingArea;
                Win.Move(hwnd,new Position{X=origin.X+8,Y=origin.Y+8,Placed=true,Width=260,Height=140});
                var rect=Win.Rect(hwnd);
                if(!origin.Contains(rect.Left+120,rect.Top+55))throw new Exception("monitor layout");
            }
            Win.Move(hwnd,new Position{Placed=true,X=160000,Y=160000});
            var restored=Win.Rect(hwnd);
            if(!Forms.Screen.AllScreens.Any(s=>s.WorkingArea.Contains(restored.Left+48,restored.Top+26))) throw new Exception("offscreen recovery");
            Console.WriteLine("Monitor bounds and recovery: "+Forms.Screen.AllScreens.Length);
            foreach(var scale in new[]{96,120,144,192})
            {
                Win.Move(hwnd,new Position{Placed=true,X=12,Y=15,Dpi=scale,Width=480,Height=220});
                var physical=Win.Measure(hwnd,new Position());
                if(Math.Abs(physical.Width-480*physical.Dpi/scale)>3)throw new Exception("DPI layout");
            }
            Win.PassThrough(hwnd,true);
            Win.PassThrough(hwnd,false);
            var before=shell.Space.Last(widget.Id).Last!.Time;
            var task=shell.Space.RefreshOne(widget);
            shell.Space.AddOrEdit(widget with{Paused=true});
            await task;
            if(before!=shell.Space.Last(widget.Id).Last!.Time)throw new Exception("stale update was accepted");
            Console.WriteLine("Paused in-flight result discarded");
            shell.Space.Delete(widget.Id);
        }
        finally
        {
            if(browser.IsVisible)browser.Close();
        }
    }
}
