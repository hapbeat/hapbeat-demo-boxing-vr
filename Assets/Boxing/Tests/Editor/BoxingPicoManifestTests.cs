using System.Xml;
using NUnit.Framework;

namespace Hapbeat.Boxing.Tests
{
    public sealed class BoxingPicoManifestTests
    {
        private const string Android="http://schemas.android.com/apk/res/android";
        private static string Value(XmlDocument xml,string name)
        {
            foreach(XmlElement e in xml.SelectNodes("/manifest/application/meta-data"))
                if(e.GetAttribute("name",Android)==name) return e.GetAttribute("value",Android);
            return null;
        }
        [Test] public void AddsVrAppAndHandsOnlyEntriesExactlyOnce()
        {
            var xml=new XmlDocument();
            xml.LoadXml("<manifest xmlns:android='http://schemas.android.com/apk/res/android'><application><meta-data android:name='controller' android:value='1' /></application></manifest>");
            Editor.BoxingPicoManifest.AddManifestEntries(xml);Editor.BoxingPicoManifest.AddManifestEntries(xml);
            Assert.That(xml.SelectNodes("/manifest/application/meta-data").Count,Is.EqualTo(2));
            Assert.That(Value(xml,"pvr.app.type"),Is.EqualTo("vr"));
            Assert.That(Value(xml,"handtracking"),Is.EqualTo("1"));
            Assert.That(Value(xml,"controller"),Is.Null);
            Assert.That(xml.SelectNodes("/manifest/uses-permission").Count,Is.EqualTo(1));
            Assert.That(((XmlElement)xml.SelectSingleNode("/manifest/uses-permission")).GetAttribute("name",Android),Is.EqualTo(Editor.BoxingPicoManifest.HandPermission));
        }
    }
}
