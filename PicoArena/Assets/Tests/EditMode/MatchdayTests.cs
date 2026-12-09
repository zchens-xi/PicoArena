using NUnit.Framework;

namespace PicoArena.Tests.EditMode
{
    public sealed class MatchdayTests
    {
        [Test]
        public void SixSeats_AreDrawnFromServerNotFilledLocally()
        {
            var blue = new RoomPlayerDto { slot=1, team=0, name="NOVA" };
            var red = new RoomPlayerDto { slot=3, team=1, name="EMBER" };
            var room = new RoomStateDto { players = new [] {red, null, blue} };
            Assert.AreSame(blue, ArenaPractice.CrewSeat(room,1));
            Assert.AreSame(red, ArenaPractice.CrewSeat(room,3));
            Assert.IsNull(ArenaPractice.CrewSeat(room,0));
            Assert.IsNull(ArenaPractice.CrewSeat(room,5));
            Assert.AreEqual(1, ArenaPractice.CountTeam(room,0));
            Assert.AreEqual(1, ArenaPractice.CountTeam(room,1));
        }

        [Test]
        public void UnavailableSeatsAndMissingSnapshotsDontInventPresence()
        {
            var invalid = new RoomPlayerDto { slot=4,team=0 };
            Assert.IsNull(ArenaPractice.CrewSeat(new RoomStateDto {players=new [] {invalid}},4));
            Assert.IsNull(ArenaPractice.CrewSeat(null,2));
            Assert.AreEqual(0,ArenaPractice.CountTeam(new RoomStateDto {players=null},1));
        }

        [Test]
        public void CrewKeyFollowsTheActiveCall()
        {
            Assert.AreEqual(ArenaLanSync.CrewAction.Request, ArenaLanSync.NextCrewAction(null, "me"));
            var call = new CrewCallDto { kind = "ask", actor = "mate" };
            Assert.AreEqual(ArenaLanSync.CrewAction.Respond, ArenaLanSync.NextCrewAction(call, "me"));
            Assert.AreEqual(ArenaLanSync.CrewAction.Waiting, ArenaLanSync.NextCrewAction(call, "mate"));
            call.kind = "ack";
            Assert.AreEqual(ArenaLanSync.CrewAction.Acknowledged, ArenaLanSync.NextCrewAction(call, "me"));
        }

        [Test]
        public void NamesStayWithinOneLineAndDoNotSplitTextElements()
        {
            Assert.AreEqual("队员", ArenaPractice.CrewName("\t"));
            Assert.AreEqual("a b", ArenaPractice.CrewName(" a\nb "));
            Assert.AreEqual("小队接应员名字…", ArenaPractice.CrewName("小队接应员名字示例"));
            Assert.AreEqual("ab😀cdef…", ArenaPractice.CrewName("ab😀cdefg"));
        }
    }
}
