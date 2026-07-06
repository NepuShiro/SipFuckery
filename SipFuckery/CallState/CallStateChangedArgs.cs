namespace SipFuckery;

public class CallStateChangedArgs : EventArgs
{
    public CallState State { get; set; }
    public string Reason { get; set; }
}