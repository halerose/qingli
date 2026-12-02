namespace PurgeWin.Services
{
    public static class AppData
    {
        public static string Folder => Path.Combine(Path.GetTempPath(), "PurgeUpdateTests");
    }
}
