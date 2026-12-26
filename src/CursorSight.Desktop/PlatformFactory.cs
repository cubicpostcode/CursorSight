// Copyright (C) 2026 Cubic Postcode
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.

using CursorSight.Core.Platform;

namespace CursorSight.Desktop;

/// <summary>The only place that chooses an operating system.</summary>
internal static class PlatformFactory
{
    /// <param name="ask">False when only the feature list is wanted: then no system asks the user for permission.</param>
    public static PlatformServices Create(bool ask = true)
    {
#if WINDOWS
        return Platform.Windows.WindowsPlatform.Create();
#else
        if (OperatingSystem.IsLinux()) return Task.Run(() => Platform.Linux.LinuxPlatform.CreateAsync(ask)).GetAwaiter().GetResult();
        if (OperatingSystem.IsMacOS()) return Platform.MacOS.MacPlatform.Create();
        return new PlatformServices
        {
            Name = "an unsupported system",
            Capabilities = new CapabilityReport(new Dictionary<Capability, CapabilityStatus>())
        };
#endif
    }
}
