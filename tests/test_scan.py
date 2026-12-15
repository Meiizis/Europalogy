"""Offline integration tests. Run after dotnet build src/Europalogy.Cli -c Release."""
from pathlib import Path
import json
import subprocess
import tempfile
import unittest

APP = Path(__file__).resolve().parents[1] / "src/Europalogy.Cli/bin/Release/net8.0/europa.dll"


class ScannerTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = Path(self.tmp.name)
        self.game = self.root / "Game 模拟"
        self.workshop = self.root / "602960"
        self.workshop.mkdir()
        self.output = self.root / "report"
        self.write("Content/ContentPackages/Vanilla.xml",
                   '<ContentPackage name="Core"><Item file="Content/items.xml"/></ContentPackage>')
        self.write("Content/items.xml", '<Items><Item identifier="oxygentank">'
                   '<Fabricate><Item identifier="nested"/></Fabricate></Item></Items>')
        self.profile()

    def write(self, path, xml):
        target = self.game / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(xml, encoding="utf-8")

    def profile(self, *manifests):
        packages = "".join(f'<package path="{p}"/>' for p in manifests)
        self.write("config_player.xml", '<config><contentpackages>'
                   '<corepackage path="Content/ContentPackages/Vanilla.xml"/>'
                   f'<regularpackages>{packages}</regularpackages></contentpackages>'
                   '<player name="do-not-export"/></config>')

    def run_cli(self, expected=0):
        result = subprocess.run(["dotnet", str(APP), "scan", "--game", str(self.game),
                                 "--workshop", str(self.workshop), "--output", str(self.output)],
                                capture_output=True)
        self.assertEqual(result.returncode, expected, result.stdout + result.stderr)
        if expected == 1:
            return
        raw = (self.output / "snapshot.json").read_text(encoding="utf-8")
        self.assertNotIn("do-not-export", raw)
        self.assertNotIn(self.tmp.name.replace("\\", "\\\\"), raw)
        return json.loads(raw)

    def test_dlc_override_and_unselected_mod(self):
        self.write("DLC/Test/filelist.xml", '<ContentPackage name="DLC" steamappid="3714450">'
                   '<Item file="%ModDir%/items.xml"/></ContentPackage>')
        self.write("DLC/Test/items.xml", '<Items><Override><Item identifier="OxygenTank"/>'
                   '</Override><Item identifier="divergathererworkstation">'
                   '<WorkstationComponent ItemsToCarry="oxygensource gte 100"/></Item></Items>')
        self.write(self.workshop / "5/filelist.xml", '<contentpackage name="extra">'
                   '<item file="%ModDir%/items.xml"/></contentpackage>')
        self.write(self.workshop / "5/items.xml", '<Override><Item identifier="oxygentank"/></Override>')
        self.profile("DLC/Test/filelist.xml")
        data = self.run_cli()
        self.assertEqual(len(data["Items"]), 4)
        self.assertEqual([i["Override"] for i in data["Items"]], [False, True, False, True])
        self.assertEqual(data["Items"][2]["Workstation"]["ItemsToCarry"], "oxygensource gte 100")
        self.assertFalse(data["Packages"][-1]["Active"])
        self.assertIn("另有 0 个需复核", (self.output / "report.md").read_text(encoding="utf-8"))

    def test_dependencies_and_conditions(self):
        self.write("LocalMods/P/filelist.xml", '<ContentPackage name="Test">'
                   '<dependency identifier="alt" names="A" ids="42" order="below"/>'
                   '<dependency identifier="missing" ids="2"/>'
                   '<filegroup><conditional dependencies="alt, ne missing" operator="And"/>'
                   '<item file="%ModDir:A%/items.xml"/></filegroup>'
                   '<filegroup><conditional dependencies="neq alt"/>'
                   '<item file="missing.xml"/></filegroup></ContentPackage>')
        self.write("LocalMods/A/filelist.xml", '<ContentPackage name="A" steamworkshopid="1"/>')
        self.write("LocalMods/A/items.xml", '<Item identifier="included"/>')
        self.write(self.workshop / "42/filelist.xml", '<ContentPackage name="B"/>')
        self.profile("LocalMods/P/filelist.xml", "LocalMods/A/filelist.xml")
        data = self.run_cli()
        self.assertEqual([i["Id"] for i in data["Items"]], ["oxygentank", "included"])
        self.assertEqual({n["Code"] for n in data["Notices"]},
                         {"dependency-identity", "order", "required-not-found"})

    def test_unselected_dependencies_do_not_enable_groups(self):
        self.write(self.workshop / "7/filelist.xml", '<contentpackage name="Absent"/>')
        self.write("LocalMods/P/filelist.xml", '<ContentPackage name="P">'
                   '<dependency identifier="test" ids="7" isoptional="True"/>'
                   '<filegroup><conditional dependencies="test"/>'
                   '<item file="missing.xml"/></filegroup></ContentPackage>')
        self.profile("LocalMods/P/filelist.xml")
        self.assertEqual(self.run_cli()["Notices"], [])

    def test_sort_cycle_names_its_members(self):
        for name, other in [("P", "Q"), ("Q", "P")]:
            self.write(f"LocalMods/{name}/filelist.xml", f'<ContentPackage name="{name}">'
                       f'<dependency names="{other}" order="Above"/></ContentPackage>')
        self.profile("LocalMods/P/filelist.xml", "LocalMods/Q/filelist.xml")
        notices = self.run_cli()["Notices"]
        self.assertEqual({n["Code"] for n in notices}, {"order", "order-cycle"})
        cycle = next(n["Detail"] for n in notices if n["Code"] == "order-cycle")
        self.assertIn("local/P", cycle)
        self.assertIn("local/Q", cycle)

    def test_workshop_discovery_and_staged_copy_are_distinct(self):
        self.game = self.root / "steamapps/common/Barotrauma"
        self.write("Content/ContentPackages/Vanilla.xml", '<ContentPackage name="Core"/>')
        staged = self.root / "staged"
        self.write(staged / "123/filelist.xml", '<ContentPackage name="enabled"/>')
        self.write(self.root / "steamapps/workshop/content/602960/123/filelist.xml",
                   '<ContentPackage name="download"/>')
        self.profile(staged / "123/filelist.xml")
        subprocess.run(["dotnet", str(APP), "scan", "--game", str(self.game), "--staged", str(staged),
                        "--output", str(self.output)], check=True, capture_output=True)
        data = json.loads((self.output / "snapshot.json").read_text(encoding="utf-8"))
        self.assertEqual([p["Name"] for p in data["Packages"] if p["Active"]], ["Core", "enabled"])
        self.assertFalse(next(p for p in data["Packages"] if p["Name"] == "download")["Active"])

    def test_unsafe_and_malformed_content_is_skipped(self):
        self.write("LocalMods/P/filelist.xml", '<ContentPackage name="P">'
                   '<Item file="%ModDir%/../outside.xml"/><Item file="%ModDir%/bad.xml"/>'
                   '<item file="%ModDir%/dtd.xml"/></ContentPackage>')
        self.write("LocalMods/outside.xml", '<item identifier="blocked"/>')
        self.write("LocalMods/P/dtd.xml", '<!DOCTYPE Items><Items/>')
        self.write("LocalMods/P/bad.xml", '<Items>')
        self.profile("LocalMods/P/filelist.xml", "LocalMods/Missing/filelist.xml")
        data = self.run_cli(2)
        self.assertEqual(len(data["Items"]), 1)
        self.assertEqual(len(data["Notices"]), 4)
        self.assertEqual({n["Code"] for n in data["Notices"]}, {"item-file", "unresolved-profile"})

    def test_input_directory_is_not_a_report_target(self):
        self.output = self.game / "report"
        self.run_cli(1)
        self.assertFalse(self.output.exists())

    def test_existing_reports_cannot_be_overwritten(self):
        self.output.mkdir()
        report = self.output / "report.md"
        report.write_text("untouched")
        self.run_cli(1)
        self.assertEqual(report.read_text(), "untouched")

    def test_diff_is_scoped_by_package_and_ignores_line_number(self):
        self.write("Content/items.xml", '<Items><Item identifier="keep"/><Item identifier="gone"/>'
                   '<Item identifier="edit" tags="a"/></Items>')
        self.run_cli()
        before = self.output / "snapshot.json"
        self.output = self.root / "after"
        self.write("Content/items.xml", '<Items>\n<Item identifier="keep"/><Item identifier="new"/>'
                   '<Item identifier="edit" tags="b"/></Items>')
        self.run_cli()
        diff = json.loads(subprocess.check_output(["dotnet", str(APP), "diff", str(before),
                                                  str(self.output / "snapshot.json")]))
        self.assertEqual({i["Id"]: i["Change"] for i in diff["ItemChanges"]},
                         {"gone": "removed", "new": "added", "edit": "modified"})


if __name__ == "__main__":
    unittest.main()
