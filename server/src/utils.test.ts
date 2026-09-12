import {test} from 'node:test';
import assert from 'node:assert/strict';
import {clampPagination, dedupeNames} from './utils.js';

test('dedupeNames 去重并跳过已存在名单', () => {
    const result = dedupeNames(['张三', ' 张三 ', '李四', '', '王五'], new Set(['李四']));
    assert.deepEqual(result.toAdd, ['张三', '王五']);
    assert.equal(result.skipped, 1); // 李四已存在(空串与重复被过滤)
});

test('clampPagination 夹紧分页参数', () => {
    assert.deepEqual(clampPagination(0, 0), {page: 1, pageSize: 20});
    assert.deepEqual(clampPagination(3, 50), {page: 3, pageSize: 50});
    assert.deepEqual(clampPagination(1, 99999), {page: 1, pageSize: 100});
    assert.deepEqual(clampPagination('abc', 'xyz'), {page: 1, pageSize: 20});
});
