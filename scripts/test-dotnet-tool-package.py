"""Pin the version output accepted by the package smoke tests."""

import unittest

from dotnet_tool_package import check_version_output


class VersionOutputTests(unittest.TestCase):
    def test_native_version(self):
        check_version_output("appsectarium 1.0.1\n", "1.0.1", "Installed .NET tool")

    def test_sdk_notice_with_version(self):
        notice = "Skipping NuGet package signature verification."
        for newline in ("\n", "\r\n"):
            with self.subTest(newline=newline):
                check_version_output(
                    f"{notice}{newline}{newline}appsectarium 1.0.1{newline}",
                    "1.0.1", "Pinned dnx invocation", sdk_command=True,
                )

    def test_sdk_notice_without_expected_version(self):
        notice = "Skipping NuGet package signature verification."
        for output in (notice, f"{notice}\nappsectarium 1.0.0"):
            with self.subTest(output=output), self.assertRaises(ValueError):
                check_version_output(output, "1.0.1", "Pinned dnx invocation", sdk_command=True)

    def test_unexpected_output_with_correct_version(self):
        with self.assertRaises(ValueError):
            check_version_output(
                "unexpected output\nappsectarium 1.0.1", "1.0.1", "Pinned dnx invocation", sdk_command=True,
            )

    def test_native_command_rejects_sdk_notice(self):
        with self.assertRaises(ValueError):
            check_version_output(
                "Skipping NuGet package signature verification.\nappsectarium 1.0.1",
                "1.0.1", "Installed .NET tool",
            )


if __name__ == "__main__":
    unittest.main()
