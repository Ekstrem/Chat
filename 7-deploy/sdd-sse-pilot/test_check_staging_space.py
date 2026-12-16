from pathlib import Path
import tempfile
import unittest

from check_staging_space import (ARCHIVE_BYTES, CONTAINERD_BYTES, CONTAINERD_INODES, NODE, PVC_BYTES, STAGING_FLOOR,
                                 STAGING_INODE_FLOOR, capacity)


class TestSpace(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.paths = {k: Path(tmp.name) / k for k in ('staging', 'containerd', 'localPath')}
        for path in self.paths.values():
            path.mkdir()
        self.budgets = {'staging': STAGING_FLOOR['serial'], 'containerd': CONTAINERD_BYTES, 'localPath': PVC_BYTES}
        self.headroom = 100_000_000
        self.inodes = {'staging': STAGING_INODE_FLOOR['serial'], 'containerd': CONTAINERD_INODES, 'localPath': 512}
        self.inode_args = {'local_path_inodes': self.inodes['localPath'], 'headroom_inodes': 128}

    def sample(self, path):
        return {'device': list(self.paths).index(path.name), 'filesystem': 'ext4',
                'availableBytes': self.budgets[path.name] + self.headroom,
                'availableInodes': self.inodes[path.name] + self.inode_args['headroom_inodes']}

    def check(self, reader=None):
        return capacity(NODE, self.paths, None, self.headroom, sample=reader or self.sample, **self.inode_args)

    def test_separate_disk_budgets_pass_without_mixing(self):
        self.assertEqual(self.check()['result'], 'PASS')

    def test_shared_disk_counts_all_three_costs_once(self):
        total = sum(self.budgets.values()) + self.headroom
        inodes = sum(self.inodes.values()) + self.inode_args['headroom_inodes']

        def all_same(path, available, available_inodes=inodes):
            return {**self.sample(path), 'device': 1, 'availableBytes': available, 'availableInodes': available_inodes}

        self.assertEqual(self.check(lambda p: all_same(p, total))['result'], 'PASS')
        self.assertEqual(self.check(lambda p: all_same(p, total - 1))['result'], 'STOP')
        self.assertEqual(self.check(lambda p: all_same(p, total, inodes - 1))['result'], 'STOP')
        group = self.check(lambda p: all_same(p, total))['filesystems'][0]
        self.assertEqual((group['requiredBytes'], group['requiredInodes']), (total, inodes))

    def test_free_bytes_do_not_substitute_for_free_inodes(self):
        def sample(path):
            facts = self.sample(path)
            return {**facts, 'availableInodes': 0} if path.name == 'containerd' else facts

        result = self.check(sample)
        self.assertEqual(result['locations']['containerd']['result'], 'MEASURED')
        self.assertEqual(result['result'], 'STOP')
        self.assertEqual(result['filesystems'][1]['availableInodes'], 0)

    def test_missing_or_below_floor_inode_budget_does_not_read_paths(self):
        for kwargs in ({}, self.inode_args | {'staging_inodes': 5}, self.inode_args | {'headroom_inodes': 0}):
            report = capacity(NODE, self.paths, None, self.headroom, **kwargs,
                              sample=lambda _: self.fail('undersized inode budget must stop before reading'))
            self.assertEqual(report['result'], 'STOP')
            self.assertIn('inode', report['reason'])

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
        self.assertEqual(capacity(NODE, self.paths, ARCHIVE_BYTES, 1, sample=forbidden)['result'], 'STOP')

    def test_exact_floors_include_outer_tar_files(self):
        self.assertEqual(STAGING_FLOOR, {'serial': 662_640_825, 'both': 930_212_025})
        report = self.check()
        self.assertEqual(report['stagingFloorBytes'], STAGING_FLOOR['serial'])
        explicit = capacity(NODE, self.paths, STAGING_FLOOR['both'] - 1, self.headroom,
                            unwrap_mode='both', sample=lambda _: self.fail('undersized budget must stop before reading'))
        self.assertEqual(explicit['result'], 'STOP')
        self.assertEqual(explicit['stagingFloorBytes'], STAGING_FLOOR['both'])

    def test_same_free_space_can_pass_serial_and_fail_both(self):
        result = capacity(NODE, self.paths, None, self.headroom, unwrap_mode='both', sample=self.sample, **self.inode_args)
        self.assertEqual(result['unwrapMode'], 'both')
        self.assertEqual(result['result'], 'STOP')
        self.assertEqual(next(group for group in result['filesystems'] if group['roles'] == ['staging'])['result'], 'STOP')

    def test_staging_overlaps_containerd_or_pvc(self):
        self.paths['staging'] = self.paths['localPath']
        self.assertEqual(self.check()['locations']['staging']['result'], 'STOP')


if __name__ == '__main__':
    unittest.main()
