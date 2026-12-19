import os
import sys
import unittest

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from perfilcerto import windows  # noqa: E402


class StartupTaskTests(unittest.TestCase):
    def test_split_command(self):
        exe, args = windows.split_command('"C:\\Python315\\pythonw.exe" "C:\\x y\\run.py" --bandeja')
        self.assertEqual(exe, "C:\\Python315\\pythonw.exe")
        self.assertEqual(args, '"C:\\x y\\run.py" --bandeja')
        self.assertEqual(windows.split_command("a.exe --bandeja"), ("a.exe", "--bandeja"))

    def test_xml_runs_on_battery_without_time_limit(self):
        xml = windows.startup_task_xml('"C:\\a&b\\PerfilCerto.exe" --bandeja', "PC\\usuario")
        self.assertIn("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>", xml)
        self.assertIn("<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>", xml)
        self.assertIn("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", xml)
        self.assertIn("<RunLevel>HighestAvailable</RunLevel>", xml)
        self.assertIn("<Command>C:\\a&amp;b\\PerfilCerto.exe</Command>", xml)
        self.assertIn("<Arguments>--bandeja</Arguments>", xml)
        self.assertIn("<UserId>PC\\usuario</UserId>", xml)


if __name__ == "__main__":
    unittest.main()
