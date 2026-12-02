#!/usr/bin/env python3
"""Build the EnviroCam firmware and upload it to the API for over-the-air updates.

    scripts/upload_firmware.py --notes "What changed"

Then pick the new version under Firmware on each device's edit page. Logs in with
TIMELAPSE_EMAIL / TIMELAPSE_PASSWORD from the environment, or asks. (Accounts with two-factor
sign-in can't use this - upload the .bin on the website's Firmware page instead.)

The version and board come from the image itself (see scripts/firmware_version.py), so commit
first: a build with uncommitted changes gets a "-dirty-<timestamp>" version. Standard library only.
"""
import argparse
import getpass
import http.cookiejar
import json
import os
import subprocess
import sys
import urllib.error
import urllib.request
import uuid

PROJECT_DIR = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DEFAULT_API = "https://timelapse-dev.azurewebsites.net"
DEFAULT_ENV = "T-SIM7670G-S3-Standard"


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--api", default=os.environ.get("TIMELAPSE_API", DEFAULT_API), help="API base URL (default %(default)s)")
    parser.add_argument("--env", default=DEFAULT_ENV, help="PlatformIO environment (default %(default)s)")
    parser.add_argument("--notes", default="", help="Shown next to the version on the website")
    parser.add_argument("--no-build", action="store_true", help="Upload the existing .pio build without rebuilding")
    parser.add_argument("--allow-dirty", action="store_true", help="Upload a build with uncommitted changes")
    parser.add_argument("--image", help="Upload this .bin instead of the .pio build (implies --no-build)")
    args = parser.parse_args()

    if not args.no_build and not args.image:
        subprocess.run(["pio", "run", "-e", args.env], cwd=PROJECT_DIR, check=True)

    image_path = args.image or os.path.join(PROJECT_DIR, ".pio", "build", args.env, "firmware.bin")
    with open(image_path, "rb") as f:
        image = f.read()
    marker = b"ENVIROCAM_FW|"
    at = image.find(marker)
    if at < 0:
        sys.exit(f"{image_path} has no firmware ID marker - is it an OTA-capable build?")
    board, version = image[at + len(marker):at + len(marker) + 128].split(b"|")[:2]
    board, version = board.decode(), version.decode()
    print(f"Image: {version} for {board}, {len(image)} bytes")
    if "-dirty" in version and not args.allow_dirty:
        sys.exit("Build has uncommitted changes - commit first, or pass --allow-dirty")

    opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
    email = os.environ.get("TIMELAPSE_EMAIL") or input("Email: ")
    password = os.environ.get("TIMELAPSE_PASSWORD") or getpass.getpass("Password: ")
    login = urllib.request.Request(
        args.api.rstrip("/") + "/api/Auth/Login",
        data=json.dumps({"email": email, "password": password}).encode(),
        headers={"Content-Type": "application/json"},
        method="POST",
    )
    try:
        opener.open(login)
    except urllib.error.HTTPError as e:
        sys.exit(f"Login failed ({e.code}): {e.read().decode(errors='replace')}")

    boundary = uuid.uuid4().hex
    body = b"".join([
        f"--{boundary}\r\nContent-Disposition: form-data; name=\"Notes\"\r\n\r\n".encode(), args.notes.encode(), b"\r\n",
        f"--{boundary}\r\nContent-Disposition: form-data; name=\"File\"; filename=\"firmware.bin\"\r\n"
        "Content-Type: application/octet-stream\r\n\r\n".encode(), image, b"\r\n",
        f"--{boundary}--\r\n".encode(),
    ])
    upload = urllib.request.Request(
        args.api.rstrip("/") + "/api/Firmware",
        data=body,
        headers={"Content-Type": f"multipart/form-data; boundary={boundary}"},
        method="POST",
    )
    try:
        with opener.open(upload) as response:
            firmware = json.load(response)
    except urllib.error.HTTPError as e:
        sys.exit(f"Upload failed ({e.code}): {e.read().decode(errors='replace')}")
    print(f"Uploaded as firmware {firmware['id']}: {firmware['version']} ({firmware['board']}). "
          "Choose it under Firmware on a device's edit page.")


if __name__ == "__main__":
    main()
