namespace ProcessEngine.Application.Ports;

public static class ProcessPermissions
{
    public const string StartProcess = "start-process";
    public const string PublishProcess = "publish-process";
    public const string ManageInstances = "manage-instances";
    public const string ManageUsers = "manage-users";

    public static bool IsKnown(string permission) =>
        permission is StartProcess or PublishProcess or ManageInstances or ManageUsers;
}
