"""D560: pull request checks workflow. Triggers, permissions, full coverage of check.sh, and the main-branch guard's logic."""
import os
import re
import subprocess
import unittest

from test_deploy_config import ROOT, load

WORKFLOWS = ROOT / '.github/workflows'


class ChecksWorkflow(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.wf = load(WORKFLOWS / 'checks.yml')

    def test_triggers_and_permissions(self):
        self.assertEqual(list(self.wf['on']), ['pull_request'])
        self.assertEqual(self.wf['on']['pull_request']['branches'], ['dev', 'main'])
        self.assertIn('edited', self.wf['on']['pull_request']['types'])
        self.assertEqual(self.wf['permissions'], {'contents': 'read'})
        for name, job in self.wf['jobs'].items():
            self.assertIn(job.get('permissions', {}), ({}, {'contents': 'read'}), name)

    def test_every_check_section_has_a_job(self):
        sections = re.search(r'\$\{\*:-([a-z ]+)\}', (ROOT / 'scripts/check.sh').read_text()).group(1).split()
        runs = [step.get('run', '') for job in self.wf['jobs'].values() for step in job['steps']]
        for section in sections:
            self.assertIn(f'./scripts/check.sh {section}', runs)
        gate = self.wf['jobs']['passed']
        self.assertEqual(set(gate['needs']), set(self.wf['jobs']) - {'passed'})
        self.assertEqual(gate['if'], 'always()')

    def run_step(self, job, **env):
        script = self.wf['jobs'][job]['steps'][0]['run']
        return subprocess.run(['bash', '-c', script], env={'PATH': os.environ['PATH'], **env}, capture_output=True).returncode

    def test_only_this_repositorys_dev_goes_into_main(self):
        for base, head, repo, allowed in [('main', 'dev', 'o/r', True), ('dev', 'feature/x', 'o/r', True),
                                          ('dev', 'feature/x', 'fork/r', True), ('main', 'feature/x', 'o/r', False),
                                          ('main', 'dev', 'fork/r', False), ('main', 'dev', '', False)]:
            with self.subTest(base=base, head=head, repo=repo):
                self.assertEqual(self.run_step('base', BASE=base, HEAD=head, HEAD_REPO=repo, REPO='o/r') == 0, allowed)

    def test_gate_needs_every_result_to_be_success(self):
        self.assertEqual(self.run_step('passed', RESULTS='success success success success'), 0)
        for bad in ('failure', 'cancelled', 'skipped'):
            self.assertNotEqual(self.run_step('passed', RESULTS=f'success {bad} success success'), 0, bad)

    def test_no_workflow_uses_pull_request_target(self):
        # GitHub blocks it by default on public repositories: such a run fails at startup and does nothing.
        for path in WORKFLOWS.glob('*.yml'):
            self.assertNotIn('pull_request_target', load(path)['on'] or {}, path.name)


if __name__ == '__main__':
    unittest.main()
