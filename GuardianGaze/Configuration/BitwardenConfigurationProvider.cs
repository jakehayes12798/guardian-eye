using Microsoft.Extensions.Configuration;
using System.Diagnostics;

namespace GuardianGaze.Configuration;

/// <summary>
/// Identifies a Bitwarden vault item and the configuration keys its username/password fields should populate.
/// </summary>
/// <param name="ItemName">The exact name of the item in the Bitwarden vault.</param>
/// <param name="UsernameConfigKey">The configuration key the item's username field is written to.</param>
/// <param name="PasswordConfigKey">The configuration key the item's password field is written to.</param>
public record BitwardenItemMapping(string ItemName, string UsernameConfigKey, string PasswordConfigKey);

/// <summary>
/// Supplies configuration values by reading named items out of the user's Bitwarden vault via the Bitwarden CLI (bw).
/// </summary>
public class BitwardenConfigurationSource(IReadOnlyList<BitwardenItemMapping> items) : IConfigurationSource
{
    public IConfigurationProvider Build(IConfigurationBuilder builder) => new BitwardenConfigurationProvider(items);
}

/// <remarks>Requires the vault to already be unlocked in this process's environment (a BW_SESSION variable
/// set by running "bw unlock" yourself beforehand; this provider never prompts for or handles your master
/// password). Any item this provider can't read (CLI missing, vault locked, item not found) is simply left
/// unset, so another configuration source added earlier, such as User Secrets, can still supply a fallback
/// value.</remarks>
public class BitwardenConfigurationProvider(IReadOnlyList<BitwardenItemMapping> items) : ConfigurationProvider
{
    public override void Load()
    {
        foreach (var item in items)
        {
            if (TryGetBitwardenField(item.ItemName, "username", out var username))
            {
                Data[item.UsernameConfigKey] = username;
            }

            if (TryGetBitwardenField(item.ItemName, "password", out var password))
            {
                Data[item.PasswordConfigKey] = password;
            }
        }
    }

    private static bool TryGetBitwardenField(string itemName, string field, out string value)
    {
        value = "";
        try
        {
            var startInfo = new ProcessStartInfo("bw")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add("get");
            startInfo.ArgumentList.Add(field);
            startInfo.ArgumentList.Add(itemName);

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            var output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit(5000);

            if (process.ExitCode != 0 || string.IsNullOrEmpty(output))
            {
                return false;
            }

            value = output;
            return true;
        }
        catch
        {
            return false;
        }
    }
}

public static class BitwardenConfigurationExtensions
{
    public static IConfigurationBuilder AddBitwarden(this IConfigurationBuilder builder, IReadOnlyList<BitwardenItemMapping> items) =>
        builder.Add(new BitwardenConfigurationSource(items));
}
