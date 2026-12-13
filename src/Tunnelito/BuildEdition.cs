namespace Tunnelito;

public static class BuildEdition
{
#if TUNNELITO_DEV
    public static bool Developer => true;
#else
    public static bool Developer => false;
#endif
    public static string DisplayName => Developer ? "Tunnelito Dev" : "Tunnelito";
}
