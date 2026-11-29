using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using BrutalForge.LobbyRelay.Wire;

namespace BrutalForge.LobbyRelay;

public sealed class LobbyRegistry
{
    private sealed class Room(string code) { public string Code=code; public Guid Host; public readonly HashSet<Guid> Members=[]; }
    private sealed class Member(Room room, bool host)
    {
        public Room Room=room; public bool Host=host; public IPEndPoint? Endpoint;
        public long Seen=Environment.TickCount64, Window=Environment.TickCount64;
        public int Packets, Bytes;
    }
    private readonly object gate=new();
    private readonly Dictionary<string,Room> rooms=[];
    private readonly Dictionary<Guid,Member> members=[];
    internal readonly ConcurrentQueue<(IPEndPoint Endpoint,byte[] Data)> Pending=[];
    private static readonly Guid ClosedPeer=new("ffffffff-ffff-ffff-ffff-ffffffffffff");
    public (string Code,Guid Token)? Create()
    {
        lock(gate)
        {
            if(rooms.Count>=1024) return null;
            const string alphabet="ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            string code;
            do { code=new string(Enumerable.Range(0,8).Select(_=>alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray()); }
            while(rooms.ContainsKey(code));
            var room=new Room(code); var token=Guid.NewGuid(); room.Host=token; room.Members.Add(token);
            rooms.Add(code,room); members.Add(token,new(room,true)); return(code,token);
        }
    }
    public (string Code,Guid Token,bool Full) Join(string code)
    {
        lock(gate)
        {
            if(!rooms.TryGetValue(code,out var room)) return(code,default,false);
            if(room.Members.Count>=8) return(code,default,true);
            var token=Guid.NewGuid(); room.Members.Add(token); members.Add(token,new(room,false));
            return(code,token,false);
        }
    }
    public void Receive(byte[] data,IPEndPoint sender)
    {
        if(!RelayProtocol.TryRead(data,out var token,out var peer)) return;
        lock(gate)
        {
            if(!members.TryGetValue(token,out var member)) return;
            var now=Environment.TickCount64;
            if(now-member.Window>=1000) { member.Window=now; member.Packets=member.Bytes=0; }
            member.Bytes+=data.Length;
            if(++member.Packets>(member.Host?2000:250) || member.Bytes>(member.Host?4194304:524288)) return;
            member.Seen=now; member.Endpoint=sender;
            if(data.Length==RelayProtocol.HeaderSize)
            { Pending.Enqueue((sender,RelayProtocol.Encode(token,default,[]))); return; }
            Member? destination; Guid target;
            if(member.Host)
            {
                if(!member.Room.Members.Contains(peer) || peer==token || !members.TryGetValue(peer,out destination)) return;
                target=peer;
            }
            else
            {
                target=member.Room.Host;
                if(!members.TryGetValue(target,out destination)) return;
                peer=token;
            }
            if(destination.Endpoint!=null)
                Pending.Enqueue((destination.Endpoint,RelayProtocol.Encode(target,peer,data.AsSpan(RelayProtocol.HeaderSize))));
        }
    }
    public void Remove(Guid token)
    {
        lock(gate)
        {
            if(!members.Remove(token,out var member)) return;
            member.Room.Members.Remove(token);
            if(member.Host)
            {
                rooms.Remove(member.Room.Code);
                foreach(var peer in member.Room.Members)
                    if(members.Remove(peer,out var client) && client.Endpoint!=null)
                        Pending.Enqueue((client.Endpoint,RelayProtocol.Encode(peer,ClosedPeer,[])));
            }
            else if(members.TryGetValue(member.Room.Host,out var host) && host.Endpoint!=null)
                Pending.Enqueue((host.Endpoint,RelayProtocol.Encode(member.Room.Host,token,[])));
        }
    }
    public void Expire()
    {
        lock(gate)
            foreach(var token in members.Where(pair=>Environment.TickCount64-pair.Value.Seen>15000).Select(pair=>pair.Key).ToArray()) Remove(token);
    }
}
