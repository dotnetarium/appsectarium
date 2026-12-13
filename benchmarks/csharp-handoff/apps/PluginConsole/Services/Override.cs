
using Microsoft.Extensions.DependencyInjection.Extensions;
public static class Override {
    public static void Register(IServiceCollection services) =>
        services.Replace(ServiceDescriptor.Scoped<IRegistrationHelperChannel, RegistrationHelperQuiet>());
}
