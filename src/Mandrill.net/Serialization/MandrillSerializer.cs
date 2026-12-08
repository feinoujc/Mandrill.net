using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Mandrill.Model;

namespace Mandrill.Serialization
{
    public static class MandrillSerializer
    {
        public static JsonSerializerOptions Instance { get; } = Create();

        internal static JsonSerializerOptions CreateContentOptions()
        {
            var opts = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            };
            opts.Converters.Add(new UnixDateTimeConverter());
            opts.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
            return opts;
        }

        private static readonly ConcurrentDictionary<MandrillInboundParseOptions, JsonSerializerOptions> InboundOptions = new();

        internal static JsonSerializerOptions ForInbound(MandrillInboundParseOptions parseOptions)
            => InboundOptions.GetOrAdd(parseOptions, CreateInbound);

        private static JsonSerializerOptions CreateInbound(MandrillInboundParseOptions parseOptions)
        {
            var opts = Create();
            opts.TypeInfoResolver = opts.TypeInfoResolver!.WithAddedModifier(typeInfo =>
            {
                if (typeInfo.Type != typeof(MandrillInboundMessageInfo))
                {
                    return;
                }

                for (var i = typeInfo.Properties.Count - 1; i >= 0; i--)
                {
                    var prop = typeInfo.Properties[i];
                    var name = (prop.AttributeProvider as MemberInfo)?.Name;

                    // a removed property is unmapped, so the reader skips its value without allocating it
                    if ((name == nameof(MandrillInboundMessageInfo.RawMsg) && !parseOptions.IncludeRawMsg) ||
                        (name == nameof(MandrillInboundMessageInfo.Attachments) && !parseOptions.IncludeAttachments) ||
                        (name == nameof(MandrillInboundMessageInfo.Images) && !parseOptions.IncludeImages))
                    {
                        typeInfo.Properties.RemoveAt(i);
                    }
                    else if (parseOptions.MaxBodyChars is int maxChars &&
                             (name == nameof(MandrillInboundMessageInfo.Html) || name == nameof(MandrillInboundMessageInfo.Text)))
                    {
                        prop.CustomConverter = new TruncatingStringConverter(maxChars);
                    }
                }
            });
            return opts;
        }

        private static JsonSerializerOptions Create()
        {
            var contentOptions = CreateContentOptions();
            var opts = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                TypeInfoResolver = new DefaultJsonTypeInfoResolver().WithAddedModifier(SkipEmptyCollectionsModifier),
            };
            opts.Converters.Add(new UnixDateTimeConverter());
            opts.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
            opts.Converters.Add(new MandrillMergeVarConverter(contentOptions));
            return opts;
        }

        private static void SkipEmptyCollectionsModifier(JsonTypeInfo typeInfo)
        {
            if (typeInfo.Kind != JsonTypeInfoKind.Object)
            {
                return;
            }

            foreach (var prop in typeInfo.Properties)
            {
                var memberInfo = prop.AttributeProvider as MemberInfo;
                var shouldSerializeMethod = memberInfo?.DeclaringType?.GetMethod(
                    $"ShouldSerialize{memberInfo.Name}",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    binder: null,
                    types: Type.EmptyTypes,
                    modifiers: null);

                if (shouldSerializeMethod?.ReturnType == typeof(bool))
                {
                    prop.ShouldSerialize = (instance, _) => (bool)shouldSerializeMethod.Invoke(instance, null)!;
                    continue;
                }

                if (prop.ShouldSerialize != null)
                {
                    continue;
                }

                if (IsCollectionType(prop.PropertyType))
                {
                    prop.ShouldSerialize = (_, value) => value is ICollection collection ? collection.Count > 0 : value != null;
                }
            }
        }

        private static bool IsCollectionType(Type type)
        {
            if (type == typeof(string) || !type.IsGenericType)
            {
                return false;
            }

            var genericType = type.GetGenericTypeDefinition();
            if (genericType == typeof(System.Collections.Generic.IList<>) ||
                genericType == typeof(System.Collections.Generic.List<>) ||
                genericType == typeof(System.Collections.Generic.IDictionary<,>) ||
                genericType == typeof(System.Collections.Generic.Dictionary<,>))
            {
                return true;
            }

            foreach (var iface in type.GetInterfaces())
            {
                if (!iface.IsGenericType)
                {
                    continue;
                }

                var ifaceType = iface.GetGenericTypeDefinition();
                if (ifaceType == typeof(System.Collections.Generic.IList<>) || ifaceType == typeof(System.Collections.Generic.IDictionary<,>))
                {
                    return true;
                }
            }

            return false;
        }
    }

    public static class MandrillSerializer<T>
    {
        public static T Deserialize(string json)
            => JsonSerializer.Deserialize<T>(json, MandrillSerializer.Instance)!;

        public static string Serialize(T value)
            => JsonSerializer.Serialize(value, MandrillSerializer.Instance);
    }
}
