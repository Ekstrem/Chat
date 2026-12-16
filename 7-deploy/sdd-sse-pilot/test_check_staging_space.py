from pathlib import Path
import tempfile
import unittest

from check_staging_space import ARCHIVE_BYTES, CONTAINERD_BYTES, NODE, PVC_BYTES, capacity


class TestSpace(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.paths = {k: Path(tmp.name) / k for k in ('staging', 'containerd', 'localPath')}
        for path in self.paths.values():
            path.mkdir()
        self.budgets = {'staging': ARCHIVE_BYTES, 'containerd': CONTAINERD_BYTES, 'localPath': PVC_BYTES}
        self.headroom = 100_000_000

    def sample(self, path):
        return {'device': list(self.paths).index(path.name), 'filesystem': 'ext4',
                'availableBytes': self.budgets[path.name] + self.headroom, 'availableInodes': 123}

    def check(self, reader=None):
        return capacity(NODE, self.paths, ARCHIVE_BYTES, self.headroom, sample=reader or self.sample)

    def test_separate_disk_budgets_pass_without_mixing(self):
        self.assertEqual(self.check()['result'], 'PASS')

    def test_shared_disk_counts_all_three_costs_once(self):
        total = sum(self.budgets.values()) + self.headroom

        def all_same(path, available):
            return {**self.sample(path), 'device': 1, 'availableBytes': available}

        self.assertEqual(self.check(lambda p: all_same(p, total))['result'], 'PASS')
        self.assertEqual(self.check(lambda p: all_same(p, total - 1))['result'], 'STOP')
        self.assertEqual(self.check(lambda p: all_same(p, total))['filesystems'][0]['requiredBytes'], total)

    def test_tmpfs_and_unreadable_containerd_are_not_passes(self):
        def blocked(path):
            if path.name == 'containerd':
                raise PermissionError('synthetic sensitive path')
            return {**self.sample(path), 'filesystem': 'tmpfs' if path.name == 'staging' else 'ext4'}

        result = self.check(blocked)
        self.assertEqual(result['result'], 'STOP')
        self.assertEqual(result['locations']['staging']['result'], 'STOP')
        self.assertEqual(result['locations']['containerd']['result'], 'NOT VERIFIED')
        self.assertNotIn('sensitive', str(result))

    def test_other_host_or_unbudgeted_staging_does_not_read_paths(self):
        def forbidden(*_):
            self.fail('unexpected filesystem read')
        self.assertEqual(capacity('another-host', self.paths, ARCHIVE_BYTES, 1, sample=forbidden)['result'], 'STOP')
        self.assertEqual(capacity(NODE, self.paths, ARCHIVE_BYTES - 1, 1, sample=forbidden)['result'], 'STOP')

    def test_staging_overlaps_containerd_or_pvc(self):
        self.paths['staging'] = self.paths['localPath']
        self.assertEqual(self.check()['locations']['staging']['result'], 'STOP')


if __name__ == '__main__':
    unittest.main()
