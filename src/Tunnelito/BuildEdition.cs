namespace Tunnelito;

public static class BuildEdition
{
#if TUNNELITO_DEV
    public static bool Developer => true;
#else
    public static bool Developer => false;
#endif
#if TUNNELITO_MULLVAD_LAB
    public static string DisplayName => "Tunnelito Lab";
    internal static bool RestoreStartupRegistration => false;
#else
    public static string DisplayName => Developer ? "Tunnelito Dev" : "Tunnelito";
    internal static bool RestoreStartupRegistration => true;
#endif
}
