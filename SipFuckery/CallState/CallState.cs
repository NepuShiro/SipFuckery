namespace SipFuckery;

public enum CallState
{
    Idle,
    Dialing,
    Ringing,
    InCall,
    LocalHeld,
    RemoteHeld,
    Ending
}