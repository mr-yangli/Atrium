using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Reflection;

namespace Atrium.Validation;

/// <summary>
/// Validates an object's DataAnnotations attributes and recursively traverses nested objects.
/// </summary>
/// <typeparam name="T">The type of object to validate.</typeparam>
public sealed class DataAnnotationsAtriumValidator<T> : IAtriumValidator<T>
    where T : notnull
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> PublicProperties = new();

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AtriumValidationError>> ValidateAsync(
        T instance,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        cancellationToken.ThrowIfCancellationRequested();

        var errors = new List<AtriumValidationError>();
        ValidateObject(
            instance,
            string.Empty,
            errors,
            new HashSet<object>(ReferenceEqualityComparer.Instance),
            cancellationToken);

        return ValueTask.FromResult<IReadOnlyList<AtriumValidationError>>(
            errors.Count == 0 ? Array.Empty<AtriumValidationError>() : errors.ToArray());
    }

    private static void ValidateObject(
        object instance,
        string memberPath,
        List<AtriumValidationError> errors,
        HashSet<object> ancestors,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var type = instance.GetType();
        var isReferenceType = !type.IsValueType;
        if (isReferenceType && !ancestors.Add(instance))
        {
            return;
        }

        try
        {
            var results = new List<ValidationResult>();
            var context = new ValidationContext(instance)
            {
                MemberName = string.IsNullOrEmpty(memberPath) ? null : memberPath,
                DisplayName = string.IsNullOrEmpty(memberPath) ? type.Name : memberPath
            };
            Validator.TryValidateObject(
                instance,
                context,
                results,
                validateAllProperties: true);

            foreach (var result in results)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var message = result.ErrorMessage ?? "The value is invalid.";
                var memberNames = result.MemberNames
                    .Where(static memberName => !string.IsNullOrWhiteSpace(memberName))
                    .ToArray();

                if (memberNames.Length == 0)
                {
                    errors.Add(new AtriumValidationError(
                        memberPath,
                        AtriumValidationError.DefaultCode,
                        message));
                    continue;
                }

                foreach (var memberName in memberNames)
                {
                    errors.Add(new AtriumValidationError(
                        CombineMemberPath(memberPath, memberName),
                        AtriumValidationError.DefaultCode,
                        message));
                }
            }

            if (IsSimpleType(type))
            {
                return;
            }

            if (instance is IDictionary dictionary)
            {
                foreach (DictionaryEntry entry in dictionary)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.Value is not null)
                    {
                        ValidateObject(
                            entry.Value,
                            memberPath + "[" + entry.Key + "]",
                            errors,
                            ancestors,
                            cancellationToken);
                    }
                }

                return;
            }

            if (instance is IEnumerable enumerable)
            {
                var elementType = GetEnumerableElementType(type);
                if (elementType is not null && IsSimpleType(elementType))
                {
                    return;
                }

                var index = 0;
                foreach (var item in enumerable)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (item is not null)
                    {
                        ValidateObject(
                            item,
                            memberPath + "[" + index + "]",
                            errors,
                            ancestors,
                            cancellationToken);
                    }

                    index++;
                }

                return;
            }

            foreach (var property in GetPublicProperties(type))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var value = property.GetValue(instance);
                if (value is not null && !IsSimpleType(value.GetType()))
                {
                    ValidateObject(
                        value,
                        CombineMemberPath(memberPath, property.Name),
                        errors,
                        ancestors,
                        cancellationToken);
                }
            }
        }
        finally
        {
            if (isReferenceType)
            {
                ancestors.Remove(instance);
            }
        }
    }

    private static PropertyInfo[] GetPublicProperties(Type type)
        => PublicProperties.GetOrAdd(
            type,
            static currentType => currentType
                .GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(static property =>
                    property.GetMethod is { IsPublic: true, IsStatic: false }
                    && property.GetIndexParameters().Length == 0)
                .ToArray());

    private static Type? GetEnumerableElementType(Type type)
    {
        if (type.IsArray)
        {
            return type.GetElementType();
        }

        var enumerableType = type.IsGenericType
            && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
                ? type
                : type.GetInterfaces()
                    .FirstOrDefault(static interfaceType =>
                        interfaceType.IsGenericType
                        && interfaceType.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        return enumerableType?.GetGenericArguments()[0];
    }

    private static bool IsSimpleType(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsPrimitive
            || type.IsEnum
            || type == typeof(string)
            || type == typeof(decimal)
            || type == typeof(DateTime)
            || type == typeof(DateTimeOffset)
            || type == typeof(TimeSpan)
            || type == typeof(Guid)
            || type == typeof(DateOnly)
            || type == typeof(TimeOnly)
            || type == typeof(Uri)
            || type == typeof(Version)
            || typeof(Type).IsAssignableFrom(type)
            || typeof(Delegate).IsAssignableFrom(type);
    }

    private static string CombineMemberPath(string parent, string memberName)
    {
        if (string.IsNullOrEmpty(parent))
        {
            return memberName;
        }

        return memberName.StartsWith("[", StringComparison.Ordinal)
            ? parent + memberName
            : parent + "." + memberName;
    }
}
