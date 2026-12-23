using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using PaintDotNet.Rendering;

namespace PerspectiveWarp
{
    /// <summary>
    /// Paint.NET has no plugin API for on-canvas UI, so everything that touches its internals lives here.
    /// If a Paint.NET update breaks the plugin, this is the file to fix.
    /// </summary>
    internal sealed class CanvasBridge
    {
        private const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private readonly Control app, canvas;
        private readonly object selection;
        public readonly Control View;
        private readonly MethodInfo docToScreen, screenToDoc;

        public CanvasBridge(Form main)
        {
            app = Find(main, "AppWorkspace") ?? throw new MissingMemberException("AppWorkspace");
            View = (Control)Get(app, "ActiveDocumentWorkspace");
            canvas = (Control)Get(View, "CanvasControl");
            selection = Get(View, "Selection");
            docToScreen = Method(View, "DocumentToScreen", typeof(Point2Double));
            screenToDoc = Method(View, "ScreenToDocument", typeof(Point2Double));
        }

        private static Control Find(Control root, string typeName)
        {
            if (root == null) return null;
            if (root.GetType().Name == typeName) return root;
            return root.Controls.Cast<Control>().Select(c => Find(c, typeName)).FirstOrDefault(c => c != null);
        }

        private static object Get(object o, string name)
        {
            for (Type t = o.GetType(); t != null; t = t.BaseType)
            {
                PropertyInfo p = t.GetProperty(name, All | BindingFlags.DeclaredOnly);
                if (p != null) return p.GetValue(o);
            }
            throw new MissingMemberException(o.GetType().Name, name);
        }

        private static MethodInfo Method(object o, string name, params Type[] args)
        {
            for (Type t = o.GetType(); t != null; t = t.BaseType)
            {
                MethodInfo m = t.GetMethod(name, All | BindingFlags.DeclaredOnly, null, args, null);
                if (m != null) return m;
            }
            throw new MissingMethodException(o.GetType().Name, name);
        }

        public Rectangle CanvasScreenBounds => canvas.RectangleToScreen(canvas.ClientRectangle);

        public Pt ToScreen(Pt p)
        {
            var r = (Point2Double)docToScreen.Invoke(View, new object[] { new Point2Double(p.X, p.Y) });
            return new Pt(r.X, r.Y);
        }

        public Pt ToDocument(Pt p)
        {
            var r = (Point2Double)screenToDoc.Invoke(View, new object[] { new Point2Double(p.X, p.Y) });
            return new Pt(r.X, r.Y);
        }

        /// <summary>Zooms one step, keeping the image point under the cursor where it is.</summary>
        public void Zoom(bool zoomIn, Pt screen)
        {
            Pt before = ToDocument(screen);
            Method(View, zoomIn ? "ZoomIn" : "ZoomOut").Invoke(View, null);
            Scroll += before - ToDocument(screen);
        }

        /// <summary>Scrolls by a distance given in screen pixels.</summary>
        public void ScrollBy(double x, double y) =>
            Scroll += ToDocument(new Pt(x, y)) - ToDocument(new Pt(0, 0));

        public Pt Scroll
        {
            get { var p = (Point2Double)Get(View, "DocumentScrollPosition"); return new Pt(p.X, p.Y); }
            set
            {
                for (Type t = View.GetType(); t != null; t = t.BaseType)
                {
                    PropertyInfo p = t.GetProperty("DocumentScrollPosition", All | BindingFlags.DeclaredOnly);
                    if (p != null) { p.SetValue(View, new Point2Double(value.X, value.Y)); return; }
                }
            }
        }

        public bool SelectionIsEmpty => (bool)Get(selection, "IsEmpty");
        private object History => Get(View, "History");

        /// <summary>The selection's corners if it is a single convex four-sided shape, otherwise null.</summary>
        public Pt[] SelectionQuad()
        {
            object geometry = Method(selection, "CreateGeometryList").Invoke(selection, null);
            var polygons = ((System.Collections.IEnumerable)Method(geometry, "GetPolygonList").Invoke(geometry, null)).Cast<object>().ToList();
            if (polygons.Count != 1) return null;
            var p = ((System.Collections.IEnumerable)polygons[0]).Cast<Point2Double>().Select(v => new Pt(v.X, v.Y)).ToList();
            if (p.Count == 5 && p[0].Equals(p[4])) p.RemoveAt(4);
            if (p.Count != 4 || !QuadMap.IsValid(p.ToArray())) return null;
            if (Pt.Cross(p[1] - p[0], p[2] - p[1]) < 0) p.Reverse();            // clockwise on screen
            int first = Enumerable.Range(0, 4).OrderBy(i => p[i].X + p[i].Y).First();   // start at the top left
            return Enumerable.Range(0, 4).Select(i => p[(first + i) & 3]).ToArray();
        }

        public void SelectQuad(Pt[] quad)
        {
            Assembly asm = app.GetType().Assembly;
            Point2Double[] points = quad.Select(p => new Point2Double(p.X, p.Y)).ToArray();
            MethodInfo set = selection.GetType().GetMethods(All)
                .First(m => m.Name == "SetContinuation" && m.GetParameters()[0].ParameterType.Name == "GeometryList");
            object geometry = Activator.CreateInstance(set.GetParameters()[0].ParameterType, new object[] { points });
            object icon = asm.GetType("PaintDotNet.HistoryFunctions.SelectAllFunction", true).GetProperty("StaticImage", All).GetValue(null);
            Type mementoType = asm.GetType("PaintDotNet.HistoryMementos.SelectionHistoryMemento", true);

            Method(View, "PushNullTool").Invoke(View, null);
            try
            {
                object memento = Activator.CreateInstance(mementoType, "Quadrilateral Select", icon, View);
                Method(selection, "PerformChanging").Invoke(selection, null);
                try
                {
                    ClearSelection();
                    set.Invoke(selection, new[] { geometry, Enum.ToObject(set.GetParameters()[1].ParameterType, 0) });   // Replace
                    Method(selection, "CommitContinuation").Invoke(selection, null);
                }
                finally { Method(selection, "PerformChanged").Invoke(selection, null); }
                object history = History;
                history.GetType().GetMethod("PushNewMemento", All).Invoke(history, new[] { memento });
            }
            finally { Method(View, "PopNullTool").Invoke(View, null); }
        }

        public void ClearSelection() => Method(selection, "Reset").Invoke(selection, null);

        /// <summary>
        /// Deselects as a normal undo step, so undoing the warp can also bring the selection back.
        /// Returns an action that takes the step back out, for when the warp is cancelled.
        /// </summary>
        public Action Deselect()
        {
            object document = Get(View, "Document"), wasDirty = Get(document, "Dirty");
            Assembly asm = app.GetType().Assembly;
            object fn = Activator.CreateInstance(asm.GetType("PaintDotNet.HistoryFunctions.DeselectFunction", true), true);
            asm.GetType("PaintDotNet.Controls.DocumentWorkspaceExtensions", true).GetMethod("ApplyFunction", All).Invoke(null, new[] { View, fn });
            return () =>
            {
                object history = History;
                Method(history, "StepBackward", typeof(IWin32Window)).Invoke(history, new object[] { View });
                Method(history, "ClearRedoStack").Invoke(history, null);
                document.GetType().GetProperty("Dirty", All).SetValue(document, wasDirty);
            };
        }

        /// <summary>
        /// Runs something once Paint.NET has completely finished with the current effect. It pumps messages while
        /// winding down, so a plain BeginInvoke would land inside it, and a cancelled effect ends by copying the
        /// original pixels back, which would wipe out whatever we had just done.
        /// </summary>
        public void AfterEffectEnds(Action a)
        {
            var timer = new Timer { Interval = 15 };
            timer.Tick += (s, e) =>
            {
                if (new System.Diagnostics.StackTrace().GetFrames().Any(f => f.GetMethod()?.Name == "RunEffectImpl")) return;
                timer.Dispose();
                a();
            };
            timer.Start();
        }
        public void RunEffect(object effectInfo) =>
            app.GetType().GetMethods(All).First(m => m.Name == "RunEffect" && m.GetParameters().Length == 1).Invoke(app, new[] { effectInfo });
    }
}
