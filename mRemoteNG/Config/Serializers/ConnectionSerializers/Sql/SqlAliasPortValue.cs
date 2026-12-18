using System.Data;

namespace mRemoteNG.Config.Serializers.ConnectionSerializers.Sql
{
    internal static class SqlAliasPortValue
    {
        internal static bool Read(object value)
        {
            int choice = value switch
            {
                bool boolean => boolean ? 1 : 0,
                sbyte signed => signed,
                byte unsigned => unsigned,
                short signed => signed,
                int signed => signed,
                long signed when signed is >= int.MinValue and <= int.MaxValue => (int)signed,
                _ => throw new DataException("Invalid SQL alias-port choice value.")
            };
            return choice switch
            {
                0 => false,
                1 => true,
                _ => throw new DataException("Invalid SQL alias-port choice value.")
            };
        }
    }
}
