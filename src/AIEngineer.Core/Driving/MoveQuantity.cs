namespace AIEngineer.Core.Driving
{
    /// <summary>Null means the entire cut. Skip choices that duplicate the whole cut.</summary>
    public static class MoveQuantity
    {
        public static int? Next(int available, int? current)
        {
            if (!current.HasValue && available > 1)
                return 1;
            if (current == 1 && available > 2)
                return 2;
            if (current == 2 && available > 5)
                return 5;
            return null;
        }
    }
}
