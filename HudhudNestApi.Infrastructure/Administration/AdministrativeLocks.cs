using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using HudhudNestApi.Domain.Administration.Enums;

namespace HudhudNestApi.Infrastructure.Administration;

/// <summary>
/// Advisory lock keys. Every path takes them in this order, which rules out a deadlock between them: idempotency key,
/// person, governorate, resource; then the assignment row, then the resource row.
/// </summary>
internal static class AdministrativeLocks
{
    public static long ForIdempotencyKey(Guid actorId, Guid key) => Hash($"idem:{actorId:N}:{key:N}");
    public static long ForPerson(Guid userId) => Hash($"person:{userId:N}");
    public static long ForGovernorate(int governorateId) => Hash($"governorate:{governorateId}");
    public static long ForResource(AdministrativeResourceType type, Guid id) => Hash($"resource:{type}:{id:N}");

    private static long Hash(string text) =>
        BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes("regional-administration:" + text)));
}
