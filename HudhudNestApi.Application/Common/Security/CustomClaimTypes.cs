using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace HudhudNestApi.Application.Common.Security;

public static class CustomClaimTypes
{
    public const string SecurityStamp = "security_stamp";

    /// <summary>Present (value "1") only on an access token minted after an administrator proved a TOTP code.</summary>
    public const string MfaVerified = "mfa";
}

