import assert from 'node:assert/strict';
import {test} from 'node:test';
import {pool, setDbDriver} from '../db.js';
import {PgDriver} from './pg.js';

function injectPool(driver: PgDriver, fakePool: unknown) {
    Object.defineProperty(driver, 'pool', {value: fakePool});
}

test('PgDriver.batch 使用同一连接提交并释放', async () => {
    const statements: string[] = [];
    let released = false;
    const client = {
        async query(sql: string) {
            statements.push(sql);
            return {rows: sql === 'SELECT 1' ? [{value: 1}] : [], rowCount: sql === 'SELECT 1' ? 1 : 0};
        },
        release() { released = true; },
    };
    const driver = new PgDriver('postgres://test/test');
    injectPool(driver, {connect: async () => client});

    const result = await driver.batch([{sql: 'SELECT 1'}]);

    assert.deepEqual(statements, ['BEGIN', 'SELECT 1', 'COMMIT']);
    assert.deepEqual(result, [{rows: [{value: 1}], rowCount: 1}]);
    assert.equal(released, true);
});

test('PgDriver.batch 语句失败时回滚并释放连接', async () => {
    const statements: string[] = [];
    let released = false;
    const failure = new Error('statement failed');
    const client = {
        async query(sql: string) {
            statements.push(sql);
            if (sql === 'INSERT') throw failure;
            return {rows: [], rowCount: 0};
        },
        release() { released = true; },
    };
    const driver = new PgDriver('postgres://test/test');
    injectPool(driver, {connect: async () => client});

    await assert.rejects(driver.batch([{sql: 'UPDATE'}, {sql: 'INSERT'}, {sql: 'COMMIT'}]), failure);

    assert.deepEqual(statements, ['BEGIN', 'UPDATE', 'INSERT', 'ROLLBACK']);
    assert.equal(released, true);
});

test('pool.batch 不会对只支持 query 的驱动降级为非原子执行', async (t) => {
    setDbDriver({query: async () => ({rows: [], rowCount: 0})});
    t.after(() => setDbDriver(null as any));

    assert.throws(() => pool.batch([{sql: 'UPDATE'}]), /不支持原子 batch/);
});
