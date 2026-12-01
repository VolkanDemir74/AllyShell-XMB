using AllyShell.Core.Data;
namespace AllyShell.Core.Theming;

public sealed record AllyTheme(string Name,string Background,string PrimaryText="#FFFFFF",string SecondaryText="#AAB3C0",string ActiveIcon="#FFFFFF",string PassiveIcon="#CBD1DA",double PassiveOpacity=.42,string ContextBackground="#E5161920",string Accent="#FFFFFF",double BackgroundDim=.72);
public static class ThemeService
{
    public static IReadOnlyList<AllyTheme> BuiltIns { get; } = [new("Gece mavisi","#090B18",ActiveIcon:"#88CFFF"),new("Grafit","#15171A",ActiveIcon:"#D9DEE5"),new("OLED siyah","#000000",ActiveIcon:"#FFFFFF"),new("Okyanus mavisi","#07253B",ActiveIcon:"#61D4EE"),new("Bordo","#310A13",ActiveIcon:"#F09AA9"),new("Zümrüt yeşili","#07271D",ActiveIcon:"#69D8A8"),new("Mor","#21102E",ActiveIcon:"#C89BEA"),new("Amber","#332207",ActiveIcon:"#FFD078"),new("Gümüş","#30343A",ActiveIcon:"#E2E7ED")];
    public static string FilePath=>Path.Combine(AllyShellPaths.Themes,"active-theme.json");
    public static Task<AllyTheme> LoadAsync()=>AtomicJsonStore.LoadAsync(FilePath,()=>BuiltIns[0]);
    public static Task SaveAsync(AllyTheme theme)=>AtomicJsonStore.SaveAsync(FilePath,theme);
}
