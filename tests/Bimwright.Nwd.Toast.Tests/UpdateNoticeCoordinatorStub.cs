namespace Bimwright.Nwd.Shared.Update
{
    // Host boundary for McpToastHost.ShowHistory. The real coordinator uses the Navisworks API, so this harness
    // replaces it with a no-op and needs no Autodesk installation.
    internal static class UpdateNoticeCoordinator
    {
        public static void TriggerFromUi() { }
    }
}
