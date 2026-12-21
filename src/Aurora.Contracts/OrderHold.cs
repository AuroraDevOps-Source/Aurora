namespace Aurora.Contracts;

public static class OrderHold
{
    public static string Message(string id)=>$"Order {id} is on hold. Clear Hold in the order editor before optimizing or routing it.";
    public static void RequireReleased(IEnumerable<TmsOrder> orders)
    {
        if(orders.FirstOrDefault(o=>o.Hold) is {} held)throw new FormatException(Message(held.Id));
    }
}
