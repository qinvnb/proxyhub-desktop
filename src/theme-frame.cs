using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace ProxyHub {
    partial class Surface {
        bool changingLook;
        Surface activePanel;
        protected DialogResult ShowPanel(Surface panel) {
            var previous=activePanel;
            activePanel=panel;
            try {return panel.ShowDialog(this);}
            finally {activePanel=previous;}
        }

        protected virtual void RefreshThemeActions() {}
        internal void ApplyLook(bool amber) {
            if(changingLook || IsDisposed || Disposing)return;
            var forms=new List<Surface>{this};
            for(int i=0;i<forms.Count;i++) {
                var modal=forms[i].activePanel;
                if(modal!=null && !modal.IsDisposed && !modal.Disposing && !forms.Contains(modal))forms.Add(modal);
                foreach(var owned in forms[i].OwnedForms) {
                    var other=owned as Surface;
                    if(other!=null && !other.IsDisposed && !other.Disposing && !forms.Contains(other))forms.Add(other);
                }
            }
            foreach(var form in forms){form.changingLook=true;form.SuspendLayout();}
            try {
                foreach(var form in forms)form.SetPalette(amber);
                foreach(var form in forms)form.RefreshThemeActions();
            } finally {
                foreach(var form in forms) {
                    form.ResumeLayout(false);
                    form.changingLook=false;
                    // WPF commits the dashboard through its own render pass.
                    if(!(form is Desk)){form.RedrawFrame();form.QueueFrame();}
                }
            }
        }
    }
}
