using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace HudhudNestApi.Application.Common.Exceptions;

public sealed class NotFoundException : Exception
{
    public NotFoundException(string message)
        : base(message)
    {
    }

    /// <summary>A not-found answer with a stable code for a localised client. Null for call sites that only carry a message.</summary>
    public NotFoundException(string message, string? code)
        : base(message)
    {
        Code = code;
    }

    public string? Code { get; }
}

