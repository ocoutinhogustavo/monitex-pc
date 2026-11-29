namespace Monitex.Config;

/// <summary>Atalho global no formato "Ctrl+Alt+F12", convertido para os valores de RegisterHotKey.</summary>
public readonly record struct Atalho(uint Modificadores, uint TeclaVirtual, string Texto)
{
    public const uint Alt = 0x1, Ctrl = 0x2, Shift = 0x4, Win = 0x8;

    public static readonly string[] Teclas =
        [.. Enumerable.Range(1, 12).Select(i => $"F{i}"), .. Enumerable.Range('A', 26).Select(c => ((char)c).ToString()), .. Enumerable.Range(0, 10).Select(i => i.ToString())];

    /// <summary>Exige ao menos um modificador, para não sequestrar uma tecla comum.</summary>
    public static bool TentarLer(string? texto, out Atalho atalho, out string? erro)
    {
        atalho = default; erro = null;
        if (string.IsNullOrWhiteSpace(texto)) { erro = "vazio"; return false; }
        var partes = texto.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        uint mods = 0; uint? vk = null; string? tecla = null;
        foreach (var p in partes)
        {
            switch (p.ToUpperInvariant())
            {
                case "CTRL": mods |= Ctrl; break;
                case "ALT": mods |= Alt; break;
                case "SHIFT": mods |= Shift; break;
                case "WIN": mods |= Win; break;
                default:
                    if (vk is not null) { erro = "só uma tecla além dos modificadores"; return false; }
                    vk = CodigoDaTecla(p.ToUpperInvariant());
                    if (vk is null) { erro = $"tecla \"{p}\" não suportada (use F1–F24, A–Z ou 0–9)"; return false; }
                    tecla = p.ToUpperInvariant();
                    break;
            }
        }
        if (vk is null) { erro = "falta a tecla (ex.: F12)"; return false; }
        if (mods == 0) { erro = "use ao menos um modificador (Ctrl, Alt, Shift ou Win)"; return false; }
        var nomes = new List<string>();
        if ((mods & Ctrl) != 0) nomes.Add("Ctrl");
        if ((mods & Alt) != 0) nomes.Add("Alt");
        if ((mods & Shift) != 0) nomes.Add("Shift");
        if ((mods & Win) != 0) nomes.Add("Win");
        nomes.Add(tecla!);
        atalho = new Atalho(mods, vk.Value, string.Join("+", nomes));
        return true;
    }

    private static uint? CodigoDaTecla(string t)
    {
        if (t.Length >= 2 && t[0] == 'F' && int.TryParse(t[1..], out int f) && f is >= 1 and <= 24) return (uint)(0x70 + f - 1);
        if (t.Length == 1 && t[0] is >= 'A' and <= 'Z') return t[0];
        if (t.Length == 1 && t[0] is >= '0' and <= '9') return t[0];
        return null;
    }
}
