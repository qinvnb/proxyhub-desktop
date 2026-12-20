using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Color=System.Drawing.Color;

namespace ProxyHub {
    // Shared by the WPF dashboard, WinForms dialogs and notification menu.
    sealed class ThemePalette {
        internal static readonly ThemePalette Day=new ThemePalette(false), Night=new ThemePalette(true);
        readonly Dictionary<string,Color> colors=new Dictionary<string,Color>();
        readonly Dictionary<string,SolidColorBrush> brushes=new Dictionary<string,SolidColorBrush>();
        readonly bool dark;
        ThemePalette(bool dark) {
            this.dark=dark;
            Add("Base",0xF3F5FA,0x090909);
            Add("Rail",0xFFFFFF,0x101010);
            Add("Card",0xFFFFFF,0x181818);
            Add("Edge",0xE4E8F1,0x303030);
            Add("Soft",0xF1F3FB,0x252525);
            Add("Hover",0xE9EDFA,0x333333);
            Add("Ink",0x19213B,0xFAFAFA);
            Add("Secondary",0x43506B,0xD6D6D6);
            Add("Muted",0x697691,0xA6A6A6);
            Add("Off",0xB2BED0,0x575757);
            Add("Accent",0x5C4BE3,0xFF982F);
            Add("Solid",0x6453E8,0xFF881A);
            Add("SolidHover",0x5340D7,0xFF9E42);
            Add("SolidPressed",0x5340D7,0xF17600);
            Add("OnSolid",0xFFFFFF,0x111111);
            Add("Wash",0xEEEBFF,0x382413);
            Add("UploadLine",0x028780,0xCFCFCF);
            Add("RelayIcon",0x028780,0xFF982F);
            Add("Good",0x008665,0x63D6A4);
            Add("GoodWash",0xE0F8EF,0x142D23);
            Add("Warning",0xAC630D,0xFFD168);
            Add("Danger",0xCC4053,0xFF7373);
            Add("Ghost",0x805AD2,0xFFA75C);
            Add("GhostWash",0xF1EBFF,0x362518);
            Add("Bolt",0x237AC4,0xFFB340);
            Add("BoltWash",0xE2F2FF,0x342817);
            Add("Vee",0xD97725,0xFF854D);
            Add("VeeWash",0xFFF0DD,0x362118);
        }
        void Add(string key,int light,int night) {
            var color=Color.FromArgb(255,Color.FromArgb(dark?night:light));
            var brush=new SolidColorBrush(System.Windows.Media.Color.FromRgb(color.R,color.G,color.B));
            brush.Freeze();
            colors.Add(key,color);
            brushes.Add(key,brush);
        }
        internal Color this[string key] {get{return colors[key];}}
        internal ResourceDictionary Resources() {
            var result=new ResourceDictionary();
            foreach(var pair in brushes)result.Add(pair.Key,pair.Value);
            return result;
        }
    }
}
