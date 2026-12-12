"""Run Google authentication tests in an ephemeral PostgreSQL container; never use an application DB."""
import os
import argparse
from pathlib import Path
import subprocess
import time
import uuid


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--no-restore", action="store_true", help="Use an already restored package graph")
    parser.add_argument("--no-build", action="store_true", help="Test a previously built assembly")
    parser.add_argument("--filter")
    parser.add_argument("--project", default="StrayCat.SocialImages.Tests",
                        help="Test project directory, e.g. StrayCat.Authentication.Tests")
    arguments = parser.parse_args()
    root = Path(__file__).resolve().parents[1]
    context = os.environ.get("AUTH_TEST_DOCKER_CONTEXT", "desktop-linux")
    docker = ["docker", "--context", context]
    name = "straycat-og-test-" + uuid.uuid4().hex[:12]
    password = uuid.uuid4().hex
    started = False
    try:
        subprocess.run(docker + ["run", "--detach", "--rm", "--name", name,
                       "--publish", "127.0.0.1::5432", "--env", "POSTGRES_USER=auth_tests",
                       "--env", "POSTGRES_PASSWORD=" + password,
                       "--env", "POSTGRES_DB=straycat_og_tests", "postgres:16-alpine"], check=True)
        started = True
        for _ in range(60):
            ready = subprocess.run(docker + ["exec", name, "pg_isready", "-U", "auth_tests", "-d", "straycat_og_tests"],
                                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
            if ready.returncode == 0:
                break
            time.sleep(0.5)
        else:
            raise RuntimeError("Isolated PostgreSQL did not become ready")
        port = subprocess.check_output(docker + ["port", name, "5432/tcp"], text=True).strip().rsplit(":", 1)[1]
        env = dict(os.environ)
        env["OG_TEST_CONNECTION"] = (
            f"Host=127.0.0.1;Port={port};Database=straycat_og_tests;Username=auth_tests;Password={password}")
        project = arguments.project.strip("/")
        command = ["dotnet", "test", f"{project}/{project}.csproj",
                   "--disable-build-servers", "--verbosity", "minimal"]
        if arguments.no_restore:
            command.append("--no-restore")
        if arguments.no_build:
            command.append("--no-build")
        if arguments.filter:
            command.extend(["--filter", arguments.filter])
        return subprocess.run(command, cwd=root, env=env).returncode
    finally:
        if started:
            subprocess.run(docker + ["rm", "--force", name], check=False, stdout=subprocess.DEVNULL)


if __name__ == "__main__":
    raise SystemExit(main())
