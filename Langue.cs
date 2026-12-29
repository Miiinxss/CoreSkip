using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Markup;

// Le francais est dans le code. Chaque autre langue est un fichier langues\xx.lang : une ligne par texte,
// le francais, une tabulation, puis la traduction. Un texte sans traduction reste en francais.
static class L
{
    const string Prefix = "langue.";
    static Dictionary<string, string> texts = new Dictionary<string, string>();
    public static string Code = "fr";
    public static CultureInfo Culture = CultureInfo.GetCultureInfo("fr-FR");

    public static List<string> Codes
    {
        get
        {
            return new[] { "fr" }.Concat(Assembly.GetExecutingAssembly().GetManifestResourceNames().Where(n => n.StartsWith(Prefix)).Select(n => n.Substring(Prefix.Length)).OrderBy(n => n)).ToList();
        }
    }

    // Nom de la langue dans sa propre langue : "English".
    public static string NameOf(string code)
    {
        string s = CultureInfo.GetCultureInfo(code).NativeName;
        return char.ToUpper(s[0]) + s.Substring(1);
    }

    // choice vide = langue de Windows, ou anglais si elle n'est pas traduite.
    public static void Use(string choice)
    {
        List<string> all = Codes;
        string windows = CultureInfo.InstalledUICulture.TwoLetterISOLanguageName, user = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        Code = all.Contains(choice) ? choice : all.Contains(user) ? user : all.Contains(windows) ? windows : all.Contains("en") ? "en" : "fr";
        Culture = Code == CultureInfo.CurrentCulture.TwoLetterISOLanguageName ? CultureInfo.CurrentCulture : CultureInfo.CreateSpecificCulture(Code);
        texts = new Dictionary<string, string>();
        if (Code == "fr") return;
        using (StreamReader r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(Prefix + Code), Encoding.UTF8))
            for (string line = r.ReadLine(); line != null; line = r.ReadLine())
            {
                string[] p = line.Split('\t');
                if (p.Length == 2 && p[1] != "") texts[p[0].Replace("\\n", "\n")] = p[1].Replace("\\n", "\n");
            }
    }

    public static string T(string french)
    {
        string s;
        return texts.TryGetValue(french, out s) ? s : french;
    }
    public static string T(string french, params object[] args) { return string.Format(Culture, T(french), args); }

    // Une cle pour le singulier, une pour le pluriel.
    public static string N(long n, string one, string many) { return T(n == 1 ? one : many, n); }

    // Charge une fenetre en traduisant les textes ecrits dans le XAML.
    public static Window LoadWindow(string resource)
    {
        using (StreamReader r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(resource), Encoding.UTF8))
        {
            string xaml = Regex.Replace(r.ReadToEnd(), "(\\s(?:Text|Content|ToolTip|Title|AutomationProperties\\.Name|Value)=\")([^\"{][^\"]*)(?=\")", m =>
            {
                string french = m.Groups[2].Value.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&#x0a;", "\n").Replace("&amp;", "&"), s = T(french);
                return s == french ? m.Value : m.Groups[1].Value + SecurityElement.Escape(s);
            });
            return (Window)XamlReader.Parse(xaml);
        }
    }
}
