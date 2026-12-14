using System;

namespace Bravestars.Perf
{
    /// <summary>
    /// Base class for events raised with <see cref="PerfKit.Raise{T}"/>. Subclasses carry no data;
    /// the payload is passed to Raise. The id is derived from the class name unless <see cref="Id"/> is overridden.
    /// </summary>
    public abstract class PerfEvent
    {
        /// <summary>Null means "derive from the class name" (ShopOpenedEvent → shop.opened).</summary>
        public virtual string Id => null;
    }

    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class PerfEventInfoAttribute : Attribute
    {
        public string DisplayName;
        /// <summary>Display only, e.g. the command that raises it ("ui.open").</summary>
        public string Source;
    }

    /// <summary>Resolves and caches the id of an event type once per type.</summary>
    public static class PerfEventId<T> where T : PerfEvent, new()
    {
        public static readonly string Value = Resolve();

        static string Resolve()
        {
            var id = new T().Id;
            return string.IsNullOrEmpty(id) ? PerfEventIdRules.FromTypeName(typeof(T).Name) : id;
        }
    }
}
